using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Portal.Core.Data;
using Portal.Core.Domain;

namespace Portal.Api.Tests.Auth;

/// <summary>
/// Base for the two test-server variants over the REAL Program composition.
/// The Development composition is what dotnet run uses locally (dev
/// appsettings, relaxed metadata requirement) — it is pinned so the tests
/// exercise exactly that, not the ambient machine's environment.
/// </summary>
public abstract class PortalApiTestFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseEnvironment("Development");
}

/// <summary>
/// Real pipeline, default JwtBearer scheme, no test authentication —
/// Program's Postgres-backed DbContext registration stays untouched: the
/// database is configured but never connected, because the 401 challenge
/// path never resolves the DbContext. That property is part of what the
/// challenge tests prove.
/// </summary>
public sealed class AnonymousPortalApiFactory : PortalApiTestFactory
{
}

/// <summary>
/// Real pipeline with two swaps so protected endpoints execute end to end
/// without Docker:
/// <list type="bullet">
/// <item>The DbContext is swapped to the InMemory provider (RemoveAll of
/// Program's options registration, then re-add with InMemory).</item>
/// <item>The header-driven test scheme becomes the DEFAULT authentication
/// scheme, so RequireAuthorization accepts requests carrying the test
/// headers and challenges ones without them.</item>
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

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<PortalDbContext>>();
            services.AddDbContext<PortalDbContext>(options =>
                options.UseInMemoryDatabase(TestDatabaseName, _databaseRoot));

            services.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                    TestAuthHandler.SchemeName, _ => { });
        });

        // The synthetic seed-admin grant is config-driven; give the test
        // realm one admin listed by sub and one listed by username (both
        // non-secrets, mirroring the dev default's posture).
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Portal:SeedAdmins"] = "seed-username;00000000-0000-0000-0000-000000000123",
            }));
    }

    public async Task InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();

        if (await db.SubApplications.AnyAsync(app => app.Key == WeatherKey))
        {
            return;
        }

        // Explicit ids so the role row's foreign key is correct without a
        // second save (InMemory assigns generated ids only at SaveChanges).
        var weather = new SubApplication
        {
            Id = 1,
            Key = WeatherKey,
            Name = "Weather",
            Route = "/weather",
            DefaultRole = SubAppRole.Viewer,
            Enabled = true,
        };
        var reports = new SubApplication
        {
            Id = 2,
            Key = ReportsKey,
            Name = "Reports",
            Route = "/reports",
            DefaultRole = null,
            Enabled = true,
        };
        var legacy = new SubApplication
        {
            Id = 3,
            Key = "legacy",
            Name = "Legacy",
            Route = "/legacy",
            DefaultRole = SubAppRole.Viewer,
            Enabled = false,
        };
        // Enabled with no default: nobody gets in unless granted — used to
        // prove a stored SubAppRole.None row never surfaces as "none".
        var broken = new SubApplication
        {
            Id = 4,
            Key = "broken",
            Name = "Broken",
            Route = "/broken",
            DefaultRole = null,
            Enabled = true,
        };
        db.SubApplications.AddRange(weather, reports, legacy, broken);
        db.UserSubAppRoles.Add(new UserSubAppRole
        {
            UserSub = "explicit-admin",
            SubApplicationId = reports.Id,
            Role = SubAppRole.Admin,
        });
        db.UserSubAppRoles.Add(new UserSubAppRole
        {
            UserSub = "none-holder",
            SubApplicationId = broken.Id,
            Role = SubAppRole.None,
        });
        await db.SaveChangesAsync();
    }

    // Explicit interface implementation: WebApplicationFactory already
    // exposes a public IAsyncDisposable.DisposeAsync, and IAsyncLifetime's
    // member must not hide it.
    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}
