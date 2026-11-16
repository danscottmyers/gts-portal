using System.Globalization;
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
using Portal.Api.Tests.Auth;
using Portal.Core.Data;
using Portal.Core.Domain;
using Portal.Core.Time;

namespace Portal.Api.Tests.Integration;

/// <summary>
/// Real Program composition with the swaps the sub-app registry endpoints
/// need (no Docker), mirroring <see cref="WeatherPortalApiFactory"/>:
/// <list type="bullet">
/// <item>The DbContext on the InMemory provider with an explicit shared root,
/// seeded with the fixture registry (weather/reports/legacy/broken) and a set
/// of role grants covering every branch the suites assert on.</item>
/// <item>The header-driven test scheme as the default authentication, with
/// CHALLENGE and FORBID redirected to the real JwtBearer scheme so 401 and
/// 403 come from the production envelope writers.</item>
/// <item><see cref="TestClock"/> replaces the system clock, so audit rows
/// carry a pinned <c>OccurredAt</c> the suites can assert exactly.</item>
/// </list>
/// The registry is seeded once per factory instance — these factories are
/// constructed per test so each scenario starts from its own store.
/// </summary>
public sealed class SubAppsPortalApiFactory : PortalApiTestFactory
{
    public const string TestDatabaseName = "portal-tests-subapps";

    /// <summary>The pinned "now" every audit row written during a test carries.</summary>
    public TestClock Clock { get; } = new("2026-11-16T19:45:00Z");

    private readonly InMemoryDatabaseRoot _databaseRoot = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<PortalDbContext>>();
            services.AddDbContext<PortalDbContext>(options =>
                options.UseInMemoryDatabase(TestDatabaseName, _databaseRoot)
                    .ConfigureWarnings(warnings => warnings.Ignore(
                        CoreEventId.ManyServiceProvidersCreatedWarning)));

            services.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                    TestAuthHandler.SchemeName, _ => { });

            // Policy outcomes reach the REAL JwtBearer envelope writers
            // (OnChallenge / OnForbidden) even though authentication runs
            // under the test scheme — the same redirect the weather factory
            // established for the 401/403 envelope assertions.
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultForbidScheme = JwtBearerDefaults.AuthenticationScheme;
            });

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);
        });

        // The same test realm shape as the weather factory: one admin listed
        // by sub and one by username (both non-secrets).
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Portal:SeedAdmins"] = $"seed-username;{WeatherPortalApiFactory.SeedAdminSub}",
            }));
    }

    /// <summary>Seeds the fixture registry and grants once per factory
    /// instance. Idempotent by key so Program's registry-seed hosted service
    /// (which runs at host start, before this method) coexists with it.</summary>
    public async Task InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();

        var weather = await SubAppTestSeed.EnsureSubAppAsync(
            db, "weather", "Weather", "/weather", SubAppRole.Viewer, enabled: true);
        var reports = await SubAppTestSeed.EnsureSubAppAsync(
            db, "reports", "Reports", "/reports", null, enabled: true);
        var legacy = await SubAppTestSeed.EnsureSubAppAsync(
            db, "legacy", "Legacy", "/legacy", SubAppRole.Viewer, enabled: false);
        var broken = await SubAppTestSeed.EnsureSubAppAsync(
            db, "broken", "Broken", "/broken", null, enabled: true);

        // Weather carries the multi-grant dataset the roles-listing suite
        // orders and filters against.
        await SubAppTestSeed.EnsureRoleAsync(db, "admin-a", weather, SubAppRole.Admin);
        await SubAppTestSeed.EnsureRoleAsync(db, "admin-b", weather, SubAppRole.Admin);
        await SubAppTestSeed.EnsureRoleAsync(db, "viewer-v", weather, SubAppRole.Viewer);
        await SubAppTestSeed.EnsureRoleAsync(db, "none-on-weather", weather, SubAppRole.None);

        // An effective sub-app admin who is NOT a portal admin (the policy's
        // second branch), a stored None row on a no-default app (bad seed
        // data), and an admin grant on a DISABLED app (never listed).
        await SubAppTestSeed.EnsureRoleAsync(db, "explicit-admin", reports, SubAppRole.Admin);
        await SubAppTestSeed.EnsureRoleAsync(db, "none-holder", broken, SubAppRole.None);
        await SubAppTestSeed.EnsureRoleAsync(db, "legacy-admin", legacy, SubAppRole.Admin);
    }
}
