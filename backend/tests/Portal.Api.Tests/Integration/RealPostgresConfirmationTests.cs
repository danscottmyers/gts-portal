using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Portal.Api.Tests.Auth;
using Portal.Core.Data;
using Portal.Core.Domain;
using Portal.Core.SeedData;
using Testcontainers.PostgreSql;
using Xunit.Abstractions;

namespace Portal.Api.Tests.Integration;

/// <summary>
/// One throwaway Postgres 16 server shared by every
/// <see cref="RealPostgresConfirmationTests"/> scenario (xUnit
/// <c>IClassFixture</c>: the container starts once per test class, ~10s, on
/// a RANDOM host port — it never touches the compose dev stack's 5432).
/// Each TEST calls <see cref="CreateFreshDatabaseAsync"/> for its own empty
/// database, so every scenario boots the API host against a fresh store and
/// the hosted migrate-then-seed runs for real through the production Npgsql
/// provider. The container is disposed (and its databases with it) when the
/// class finishes.
/// </summary>
public sealed class RealPostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer _container = null!;

    public async Task InitializeAsync()
    {
        // The compose dev stack's image and credentials, so the confirmation
        // runs against the same server shape `dotnet run` uses locally.
        // (Testcontainers 4.x takes the image in the constructor — the
        // parameterless builder is obsolete.)
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithUsername("portal")
            .WithPassword("portal-dev")
            .Build();

        await _container.StartAsync();
    }

    /// <summary>
    /// Creates a uniquely-named, EMPTY database on the shared server and
    /// returns the connection string pointing at it. The admin connection
    /// targets the server's default <c>postgres</c> database (the container
    /// user is its superuser); the identifier is generated here and quoted,
    /// so no caller input can reach the SQL.
    /// </summary>
    public async Task<string> CreateFreshDatabaseAsync()
    {
        var databaseName = $"portal_confirm_{Guid.NewGuid():N}";

        var admin = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = "postgres",
        };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync();
        await using var create = new NpgsqlCommand(
            $"CREATE DATABASE \"{databaseName}\"", connection);
        await create.ExecuteNonQueryAsync();

        return new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = databaseName,
        }.ConnectionString;
    }

    // Explicit Task-returning bridge over the container's ValueTask
    // disposal, so xUnit's IAsyncLifetime contract is met with the full
    // container teardown.
    public Task DisposeAsync() =>
        _container is null ? Task.CompletedTask : _container.DisposeAsync().AsTask();
}

/// <summary>
/// The real-Postgres confirmation suite — the deferred Task 7 risk items the
/// EF InMemory tests structurally cannot prove, run against a REAL server
/// through the PRODUCTION Npgsql provider (the connection string is the only
/// database-side override; there is no InMemory swap, so the hosted
/// migrate-then-seed executes for real at every host start):
/// <list type="bullet">
/// <item>host start migrates a fresh database and seeds the registry
/// exactly once — the wiring <c>RegistrySeedHostedService</c> now performs,
/// making <c>docker compose up -d &amp;&amp; dotnet run</c> a zero-command
/// database bootstrap;</item>
/// <item>the <c>user_sub_app_roles</c> unique index is actually enforced
/// (23505) — InMemory enforces no indexes at all;</item>
/// <item><c>audit_log.occurred_at</c> round-trips through Npgsql's
/// <c>timestamp with time zone</c> with ticks and Kind intact — the real
/// provider half of the <c>NormalizeOnWrite</c>/<c>MarkUtcOnRead</c>
/// contract;</item>
/// <item>the grant/revoke/audit flow works over real SQL — snake_case
/// tables, the foreign key and parameter binding under the exact endpoint
/// code the InMemory suite already covers;</item>
/// <item>the concurrent-PUT race behavior is pinned AS OBSERVED — the
/// decision log's accepted posture, without changing endpoint code.</item>
/// </list>
/// Every test is Docker-gated: the plain suite excludes it with
/// <c>--filter "RequiresDocker!=true"</c>; a Docker-up run includes it with
/// <c>--filter "RequiresDocker=true"</c>.
/// </summary>
[Trait("RequiresDocker", "true")]
public class RealPostgresConfirmationTests : IClassFixture<RealPostgresFixture>
{
    private readonly RealPostgresFixture _fixture;
    private readonly ITestOutputHelper _output;

    public RealPostgresConfirmationTests(
        RealPostgresFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task Host_start_migrates_a_fresh_database_and_seeds_the_registry_exactly_once()
    {
        // Arrange — an empty database and a host with NO fixture seeding:
        // everything (schema and registry row) must come from Program's
        // hosted service at start.
        var connectionString = await _fixture.CreateFreshDatabaseAsync();
        await using var factory = new RealPostgresPortalApiFactory(connectionString);
        var client = factory.CreateClient();

        // Act — an authenticated request exercises the pipeline; the
        // migrate+seed already happened inside host start (a hosted service
        // completes before the server accepts its first request).
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "pg-checker");
        var response = await client.GetAsync("/api/v1/subapps");

        // Assert — the wire sees the registry row...
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await ParseAsync(response);
        body.RootElement.GetProperty("data").GetProperty("subApps").EnumerateArray()
            .Should().ContainSingle(app => app.GetProperty("key").GetString() == "weather");

        // ...and the database really holds the applied migration, the seeded
        // registry row EXACTLY once, and no grant/audit rows (the queries
        // themselves prove every mapped table exists).
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();

        (await db.Database.GetAppliedMigrationsAsync())
            .Should().ContainSingle().Which.Should().Be("20261116130139_Initial");
        (await db.SubApplications.CountAsync(app => app.Key == "weather")).Should().Be(1);
        (await db.SubApplications.CountAsync())
            .Should().Be(SubAppRegistry.SubApplications.Count);
        (await db.UserSubAppRoles.CountAsync()).Should().Be(0);
        (await db.AuditLogEntries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task The_user_sub_app_roles_unique_index_is_enforced_by_postgres()
    {
        // Arrange — the host boots (migrate+seed), then a scoped context
        // inserts two rows for the SAME (userSub, sub-application): the
        // behavior InMemory cannot show, because it enforces no indexes.
        var connectionString = await _fixture.CreateFreshDatabaseAsync();
        await using var factory = new RealPostgresPortalApiFactory(connectionString);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        var weather = await db.SubApplications.SingleAsync(app => app.Key == "weather");

        db.UserSubAppRoles.Add(new UserSubAppRole
        {
            UserSub = "duplicate-user",
            SubApplicationId = weather.Id,
            Role = SubAppRole.Viewer,
        });
        await db.SaveChangesAsync();

        db.UserSubAppRoles.Add(new UserSubAppRole
        {
            UserSub = "duplicate-user",
            SubApplicationId = weather.Id,
            Role = SubAppRole.Admin,
        });

        // Act + Assert — the second SaveChanges hits the unique index: the
        // provider-level failure is PostgresException 23505 (a UNIQUE
        // violation — NOT the foreign key, which both rows satisfy).
        var act = () => db.SaveChangesAsync();
        (await act.Should().ThrowAsync<DbUpdateException>())
            .Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }

    [Fact]
    public async Task Audit_occurred_at_round_trips_utc_ticks_through_timestamptz()
    {
        // Arrange — the real provider is the untested half of the audit
        // timestamp contract: Npgsql 8 maps `timestamp with time zone` and
        // REJECTS non-UTC DateTime values, so the write-side converter must
        // actually deliver UTC. The written instants carry non-zero
        // milliseconds because the column's precision is MICROseconds — a
        // millisecond-precise instant survives the round trip exactly.
        var connectionString = await _fixture.CreateFreshDatabaseAsync();
        await using var factory = new RealPostgresPortalApiFactory(connectionString);

        var utcInstant = new DateTime(2026, 11, 16, 19, 45, 7, 123, DateTimeKind.Utc);
        // Kind=Local exercises the converter's conversion arm: Npgsql would
        // reject it raw, so reaching the database at all proves
        // NormalizeOnWrite converted it — and it must read back as the SAME
        // instant, marked UTC.
        var localInstant = new DateTime(2026, 11, 16, 13, 45, 7, 456, DateTimeKind.Local);

        await using (var writeScope = factory.Services.CreateAsyncScope())
        {
            var db = writeScope.ServiceProvider.GetRequiredService<PortalDbContext>();
            db.AuditLogEntries.Add(new AuditLogEntry
            {
                ActorSub = "clock-checker",
                Action = "probe.utc",
                Target = "timestamp-contract",
                OccurredAt = utcInstant,
            });
            db.AuditLogEntries.Add(new AuditLogEntry
            {
                ActorSub = "clock-checker",
                Action = "probe.local",
                Target = "timestamp-contract",
                OccurredAt = localInstant,
            });
            await db.SaveChangesAsync();
        }

        // Act — a fresh scope with no tracked entities: what comes back is
        // what the database stored.
        await using (var readScope = factory.Services.CreateAsyncScope())
        {
            var db = readScope.ServiceProvider.GetRequiredService<PortalDbContext>();
            var rows = await db.AuditLogEntries.AsNoTracking().ToListAsync();

            var utcRow = rows.Single(row => row.Action == "probe.utc");
            utcRow.OccurredAt.Should().Be(utcInstant);
            utcRow.OccurredAt.Kind.Should().Be(DateTimeKind.Utc);

            var localRow = rows.Single(row => row.Action == "probe.local");
            localRow.OccurredAt.Should().Be(localInstant.ToUniversalTime());
            localRow.OccurredAt.Kind.Should().Be(DateTimeKind.Utc);
        }
    }

    [Fact]
    public async Task Grant_revoke_and_audit_round_trip_over_the_real_database()
    {
        // Arrange — the whole Task 7 mutation flow through REAL SQL, under
        // the exact endpoint code the InMemory suite covers. The caller is
        // the config-declared seed admin (sub), so the admin gate passes on
        // its synthetic-grant branch.
        var connectionString = await _fixture.CreateFreshDatabaseAsync();
        await using var factory = new RealPostgresPortalApiFactory(connectionString);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(
            TestAuthHandler.UserSubHeader, WeatherPortalApiFactory.SeedAdminSub);

        // Act 1 — PUT grants admin to pg-user.
        var putResponse = await PutGrantAsync(client, "pg-user", "admin");
        putResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var putBody = await ParseAsync(putResponse))
        {
            var assignment = putBody.RootElement.GetProperty("data");
            assignment.GetProperty("userSub").GetString().Should().Be("pg-user");
            assignment.GetProperty("role").GetString().Should().Be("admin");
        }

        // The listing shows the assignment.
        var listResponse = await client.GetAsync("/api/v1/subapps/weather/roles");
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var listBody = await ParseAsync(listResponse))
        {
            listBody.RootElement.GetProperty("data").EnumerateArray()
                .Should().ContainSingle(assignment =>
                    assignment.GetProperty("userSub").GetString() == "pg-user" &&
                    assignment.GetProperty("role").GetString() == "admin");
        }

        // Assert 1 — exactly one audit row, read from the REAL table: the
        // actor is the acting admin, the target names the app and user, the
        // detail carries the granted role, and the timestamp came back UTC
        // through the timestamptz column.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
            var grantAudit = await db.AuditLogEntries.AsNoTracking().SingleAsync();
            grantAudit.Action.Should().Be("role.granted");
            grantAudit.ActorSub.Should().Be(WeatherPortalApiFactory.SeedAdminSub);
            grantAudit.Target.Should().Be("weather:pg-user");
            grantAudit.Detail.Should().Be("""{"role":"admin"}""");
            grantAudit.OccurredAt.Kind.Should().Be(DateTimeKind.Utc);
        }

        // Act 2 — DELETE revokes.
        var deleteResponse = await client.DeleteAsync("/api/v1/subapps/weather/roles/pg-user");
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Assert 2 — the grant row is gone; the audit trail holds BOTH
        // changes, the revoked row's detail carrying the REMOVED role.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
            (await db.UserSubAppRoles.CountAsync(role => role.UserSub == "pg-user"))
                .Should().Be(0);

            var audits = await db.AuditLogEntries.AsNoTracking()
                .OrderBy(audit => audit.Id).ToListAsync();
            audits.Select(audit => audit.Action)
                .Should().Equal(["role.granted", "role.revoked"]);
            audits[1].Target.Should().Be("weather:pg-user");
            audits[1].Detail.Should().Be("""{"role":"admin"}""");
        }
    }

    [Fact]
    public async Task Concurrent_grants_for_one_pair_leave_one_row_and_never_leak_a_stack_trace()
    {
        // Arrange — the decision log's open question, pinned AS OBSERVED.
        // Two simultaneous PUTs for the SAME (userSub, sub-app) race the
        // endpoint's read-then-insert upsert: both may read "no row yet" and
        // both may INSERT. The endpoint code is deliberately NOT changed
        // here — this test records what the accepted posture does on a real
        // server. (InMemory serializes, so it can never show this.)
        var connectionString = await _fixture.CreateFreshDatabaseAsync();
        await using var factory = new RealPostgresPortalApiFactory(connectionString);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(
            TestAuthHandler.UserSubHeader, WeatherPortalApiFactory.SeedAdminSub);

        var first = PutGrantAsync(client, "race-user", "viewer");
        var second = PutGrantAsync(client, "race-user", "contributor");
        var responses = await Task.WhenAll(first, second);

        // The observed outcome is REPORTED (visible at diagnostic verbosity)
        // so the decision log's record stays checkable on every run: the
        // exact status pair decides which upsert branch each PUT took.
        _output.WriteLine(
            $"concurrent-PUT outcomes: {responses[0].StatusCode:D} / {responses[1].StatusCode:D}");

        // Assert — at least one grant lands; the real-Postgres outcome
        // (recorded in the decision log) is one 200 plus one 500
        // INTERNAL_ERROR envelope — the loser's INSERT hits the unique
        // index and the global error middleware answers the SAFE envelope.
        // Whether the requests actually overlap is timing-dependent: a
        // non-overlapping pair yields two 200s (the second upserts in
        // place), which the assertions below accept too.
        var successes = responses.Count(response => response.StatusCode == HttpStatusCode.OK);
        successes.Should().BeGreaterThanOrEqualTo(1, "at least one grant must land");

        foreach (var response in responses.Where(response => response.StatusCode != HttpStatusCode.OK))
        {
            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            using var body = await ParseAsync(response);
            var error = body.RootElement.GetProperty("error");
            error.GetProperty("code").GetString().Should().Be("INTERNAL_ERROR");
            error.GetProperty("message").GetString().Should()
                .Be("Something went wrong on our end. We're working to fix it.");
            // The failure contract: no exception type or stack trace in the
            // wire body.
            body.RootElement.ToString().Should().NotContain("Exception");
            body.RootElement.ToString().Should().NotContain("StackTrace");
        }

        // The unique index held regardless of who won: exactly one grant
        // row for the pair, and one audit row per SUCCESSFUL PUT.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        var grants = await db.UserSubAppRoles.AsNoTracking()
            .Where(role => role.UserSub == "race-user").ToListAsync();
        // The surviving row must carry one of the two REQUESTED roles —
        // a landed PUT is an upsert of its own request, never a drift into
        // some other role value.
        grants.Should().ContainSingle().Which.Role.Should()
            .BeOneOf(SubAppRole.Viewer, SubAppRole.Contributor);
        (await db.AuditLogEntries.AsNoTracking()
            .CountAsync(audit => audit.Target == "weather:race-user"))
            .Should().Be(successes);
    }

    // -- helpers -----------------------------------------------------------

    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response)
    {
        await using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }

    private static async Task<HttpResponseMessage> PutGrantAsync(
        HttpClient client, string userSub, string role)
    {
        using var content = new StringContent(
            $$"""{"userSub":"{{userSub}}","role":"{{role}}"}""",
            Encoding.UTF8,
            "application/json");
        return await client.PutAsync("/api/v1/subapps/weather/roles", content);
    }

    /// <summary>
    /// The real-Program host over a REAL fresh Postgres database: Program's
    /// Npgsql PROVIDER stays (the DbContext registration is rebuilt with the
    /// same <c>UseNpgsql</c> shape, pointed at the scenario's fresh database
    /// — the established factory swap, no InMemory), the header-driven test
    /// scheme replaces Keycloak with CHALLENGE/FORBID answered by the real
    /// JwtBearer envelope writers, and the seed-admin config admits the
    /// synthetic admin the role-management suite uses. No fixture seeding —
    /// the hosted migrate+seed is the only writer at host start. The
    /// EF-internal-service-provider heuristic warning is ignored for the
    /// same reason the InMemory factories state: one host per scenario
    /// here, MANY hosts per test run.
    /// </summary>
    private sealed class RealPostgresPortalApiFactory : PortalApiTestFactory
    {
        private readonly string _connectionString;

        public RealPostgresPortalApiFactory(string connectionString) =>
            _connectionString = connectionString;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<PortalDbContext>>();
                services.AddDbContext<PortalDbContext>(options =>
                    options.UseNpgsql(_connectionString)
                        .ConfigureWarnings(warnings => warnings.Ignore(
                            CoreEventId.ManyServiceProvidersCreatedWarning)));

                services.AddAuthentication(TestAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                        TestAuthHandler.SchemeName, _ => { });

                // Policy outcomes reach the REAL JwtBearer envelope writers,
                // the same redirect the InMemory factories established.
                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                    options.DefaultForbidScheme = JwtBearerDefaults.AuthenticationScheme;
                });
            });

            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Portal:SeedAdmins"] =
                        $"seed-username;{WeatherPortalApiFactory.SeedAdminSub}",
                }));
        }
    }
}
