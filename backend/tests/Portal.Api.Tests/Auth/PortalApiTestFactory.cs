using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Portal.Core.Data;
using Portal.Core.Domain;

namespace Portal.Api.Tests.Auth;

/// <summary>
/// Base for the test-server variants over the REAL Program composition.
/// The Development composition is what dotnet run uses locally (dev
/// appsettings, relaxed metadata requirement) — it is pinned so the tests
/// exercise exactly that, not the ambient machine's environment.
///
/// The swaps the authenticated variants share live here as opt-in helpers
/// (decision log, 2026-11-18): <see cref="SwapPortalDbContext"/>,
/// <see cref="UseTestAuthScheme"/>, <see cref="RouteAuthOutcomesToJwtBearer"/>
/// and <see cref="UseSeedAdmins"/>. The block was previously copied whole
/// into three factories (weather, sub-apps, real-Postgres) and partially
/// into <see cref="AuthenticatedPortalApiFactory"/>; the helpers are the
/// single copy. <see cref="AnonymousPortalApiFactory"/> deliberately does
/// not opt in — its no-DB, no-hosted-services posture is the property its
/// suite proves.
/// </summary>
public abstract class PortalApiTestFactory : WebApplicationFactory<Program>
{
    /// <summary>The sub value the shared test realm lists in
    /// <c>Portal:SeedAdmins</c> — the identity every suite that asserts an
    /// admin-only path signs in as. Non-secret, mirroring the dev default's
    /// posture. Lives here (not on a concrete factory) because three
    /// factories configure the same pair.</summary>
    public const string SeedAdminSub = "00000000-0000-0000-0000-000000000123";

    /// <summary>The username paired with <see cref="SeedAdminSub"/> in
    /// <c>Portal:SeedAdmins</c>: one admin listed by sub, one by username,
    /// so both matcher branches are exercised.</summary>
    public const string SeedAdminUsername = "seed-username";

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseEnvironment("Development");

    /// <summary>
    /// Replaces Program's Postgres-backed <see cref="PortalDbContext"/>
    /// registration with one built by <paramref name="configure"/> — the
    /// InMemory provider locally, the real Npgsql provider in the
    /// Docker-gated confirmation suite. Every provider built here ignores
    /// EF's <c>ManyServiceProvidersCreatedWarning</c>: one host per
    /// scenario means many hosts per test run, past ~20 of which EF's
    /// process-wide heuristic warning throws — production builds exactly
    /// one provider, so the premise does not apply to these hosts.
    /// </summary>
    protected static void SwapPortalDbContext(
        IWebHostBuilder builder,
        Action<DbContextOptionsBuilder> configure)
    {
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<PortalDbContext>>();
            services.AddDbContext<PortalDbContext>(options =>
            {
                configure(options);
                options.ConfigureWarnings(warnings => warnings.Ignore(
                    CoreEventId.ManyServiceProvidersCreatedWarning));
            });
        });
    }

    /// <summary>
    /// Registers the header-driven <see cref="TestAuthHandler"/> scheme, so
    /// RequireAuthorization accepts requests carrying the test headers and
    /// challenges those without them. Pairs with
    /// <see cref="RouteAuthOutcomesToJwtBearer"/> when a suite must observe
    /// the production envelope writers for 401/403.
    /// </summary>
    protected static void UseTestAuthScheme(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
            services.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                    TestAuthHandler.SchemeName, _ => { }));
    }

    /// <summary>
    /// Sends CHALLENGE and FORBID to the REAL JwtBearer scheme even though
    /// authentication runs under the test scheme — otherwise an
    /// unauthenticated call and a policy failure would be answered by the
    /// bare framework 401/403 the test scheme's default handler emits
    /// instead of the production envelope writers (which have no events).
    /// </summary>
    protected static void RouteAuthOutcomesToJwtBearer(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultForbidScheme = JwtBearerDefaults.AuthenticationScheme;
            }));
    }

    /// <summary>
    /// Adds the shared test realm's <c>Portal:SeedAdmins</c> configuration —
    /// one admin listed by username and one by sub (both non-secrets,
    /// mirroring the dev default's posture). The synthetic seed-admin grant
    /// is config-driven, so every authenticated variant needs this.
    /// </summary>
    protected static void UseSeedAdmins(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Portal:SeedAdmins"] = $"{SeedAdminUsername};{SeedAdminSub}",
            }));
    }
}

/// <summary>
/// Real pipeline, default JwtBearer scheme, no test authentication —
/// Program's Postgres-backed DbContext registration stays untouched: the
/// database is configured but never connected, because the 401 challenge
/// path never resolves the DbContext. That property is part of what the
/// challenge tests prove — and it is why Program's registry-seed hosted
/// service (Task 7) is REMOVED here: the seeder legitimately resolves the
/// DbContext at host start, which would both blur the property above and,
/// on a machine with a real local Postgres running, write seed rows into
/// it during the test run. The authenticated factories keep it.
/// </summary>
public sealed class AnonymousPortalApiFactory : PortalApiTestFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IHostedLifecycleService>();
        });
    }
}

/// <summary>
/// Real pipeline with two swaps so protected endpoints execute end to end
/// without Docker:
/// <list type="bullet">
/// <item>The DbContext is swapped to the InMemory provider (via
/// <see cref="PortalApiTestFactory.SwapPortalDbContext"/>).</item>
/// <item>The header-driven test scheme becomes a registered scheme
/// (<see cref="PortalApiTestFactory.UseTestAuthScheme"/>), so
/// RequireAuthorization accepts requests carrying the test headers.
/// Unlike the integration factories below, challenge/forbid are NOT
/// redirected to JwtBearer — this variant's suites pin data shapes, not
/// the 401/403 envelopes (those are proven by
/// <c>AuthenticationEnvelopeTests</c> over the anonymous factory).</item>
/// </list>
/// The registry data is seeded once per fixture (xUnit calls IAsyncLifetime
/// on class fixtures). The seed passes an EXPLICIT
/// <see cref="InMemoryDatabaseRoot"/>: AddDbContext registers scoped options
/// by default, so each scope would otherwise build its own InMemory store
/// and the seed would never be visible to the request pipeline. The explicit
/// root makes one store shared by name.
/// </summary>
public sealed class AuthenticatedPortalApiFactory : PortalApiTestFactory, IAsyncLifetime
{
    public const string TestDatabaseName = "portal-tests-authenticated";

    public static readonly string WeatherKey = "weather";
    public static readonly string ReportsKey = "reports";

    private readonly InMemoryDatabaseRoot _databaseRoot = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        SwapPortalDbContext(builder, options =>
            options.UseInMemoryDatabase(TestDatabaseName, _databaseRoot));

        UseTestAuthScheme(builder);

        // The synthetic seed-admin grant is config-driven; give the test
        // realm one admin listed by sub and one listed by username (both
        // non-secrets, mirroring the dev default's posture).
        UseSeedAdmins(builder);
    }

    public async Task InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();

        // Idempotent BY KEY — not "weather exists → skip everything":
        // Program's registry-seed hosted service runs at host start (during
        // the Services access above) and may already have inserted weather,
        // so a suite-level early return would silently drop the rest of the
        // fixture. Each row is ensured individually.
        await SubAppTestSeed.EnsureSubAppAsync(
            db, WeatherKey, "Weather", "/weather", SubAppRole.Viewer, enabled: true);
        var reports = await SubAppTestSeed.EnsureSubAppAsync(
            db, ReportsKey, "Reports", "/reports", null, enabled: true);
        await SubAppTestSeed.EnsureSubAppAsync(
            db, "legacy", "Legacy", "/legacy", SubAppRole.Viewer, enabled: false);
        var broken = await SubAppTestSeed.EnsureSubAppAsync(
            db, "broken", "Broken", "/broken", null, enabled: true);

        // Explicit ids are no longer pinned: the grant rows take their
        // foreign key from the resolved entity, whatever id the store
        // assigned (the hosted seeder may have inserted weather first).
        await SubAppTestSeed.EnsureRoleAsync(db, "explicit-admin", reports, SubAppRole.Admin);

        // Enabled with no default: nobody gets in unless granted — used to
        // prove a stored SubAppRole.None row never surfaces as "none".
        await SubAppTestSeed.EnsureRoleAsync(db, "none-holder", broken, SubAppRole.None);
    }

    // Explicit interface implementation: WebApplicationFactory already
    // exposes a public IAsyncDisposable.DisposeAsync, and IAsyncLifetime's
    // member must not hide it.
    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}
