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
using Portal.Modules.Weather;
using Portal.Modules.Weather.Nws;

namespace Portal.Api.Tests.Integration;

/// <summary>
/// Pins "now" for the whole host so the fixture-driven report is
/// deterministic end to end — the today window, the current-period choice
/// and <c>observedAt</c> all flow from <see cref="IClock"/>. Tests advance it
/// between calls to prove a served report PREDATES the response that carried
/// it (the stale-serve contract).
/// </summary>
public sealed class TestClock : IClock
{
    public TestClock(string isoUtc) => UtcNow = Parse(isoUtc);

    public DateTime UtcNow { get; private set; }

    public void Set(string isoUtc) => UtcNow = Parse(isoUtc);

    private static DateTime Parse(string isoUtc) => DateTime.Parse(
        isoUtc, CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}

/// <summary>
/// Real Program composition with the swaps the weather endpoints need
/// (no Docker):
/// <list type="bullet">
/// <item>DbContext on the InMemory provider with an explicit shared root,
/// seeded with the weather sub-app row (enabled or disabled — the disabled
/// variant drives the 403 suite).</item>
/// <item>The header-driven test scheme as the default authentication;
/// CHALLENGE and FORBID are redirected to the real JwtBearer scheme so an
/// unauthenticated call and a policy failure are answered by the production
/// envelope writers (the test scheme has no events).</item>
/// <item><see cref="TestClock"/> replaces the module's system clock.</item>
/// <item>The NWS and Census Geocoder HttpClients get stub primary handlers —
/// requests never leave the process.</item>
/// </list>
/// </summary>
public sealed class WeatherPortalApiFactory : PortalApiTestFactory
{
    public const string TestDatabaseName = "portal-tests-weather";

    public const string SeedAdminSub = "00000000-0000-0000-0000-000000000123";

    private readonly InMemoryDatabaseRoot _databaseRoot = new();
    private readonly bool _weatherEnabled;
    private readonly int _reportCacheSeconds;

    public TestClock Clock { get; } = new("2026-11-16T19:45:00Z");

    public NwsStubHandler Nws { get; } = new();

    public GeocoderStubHandler Geocoder { get; } = new();

    /// <param name="weatherEnabled">Seeds the registry row enabled (default)
    /// or disabled (the 403 suite).</param>
    /// <param name="reportCacheSeconds">Overrides the 10-minute fresh-report
    /// cache. Zero disables fresh caching entirely, which is how the
    /// stale-serve suite forces every call down the upstream path while the
    /// last-good entry (24h) survives.</param>
    public WeatherPortalApiFactory(bool weatherEnabled = true, int reportCacheSeconds = 600)
    {
        _weatherEnabled = weatherEnabled;
        _reportCacheSeconds = reportCacheSeconds;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<PortalDbContext>>();
            services.AddDbContext<PortalDbContext>(options =>
                options.UseInMemoryDatabase(TestDatabaseName, _databaseRoot)
                    // Every per-test host builds its own EF internal service
                    // provider — that is the point of factory-per-test
                    // isolation. Past ~20 hosts in one test run, EF's
                    // process-wide heuristic warning throws; production
                    // builds exactly one provider, so the premise does not
                    // apply here and the warning is ignored for these hosts.
                    .ConfigureWarnings(warnings => warnings.Ignore(
                        CoreEventId.ManyServiceProvidersCreatedWarning)));

            services.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                    TestAuthHandler.SchemeName, _ => { });

            // Policy outcomes reach the REAL JwtBearer envelope writers
            // (OnChallenge / OnForbidden) even though authentication runs
            // under the test scheme — otherwise the E2E could only see the
            // bare framework 401/403 the test scheme's default handler
            // emits.
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultForbidScheme = JwtBearerDefaults.AuthenticationScheme;
            });

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            services.AddHttpClient(NwsClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Nws);
            services.AddHttpClient(CensusGeocoderClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Geocoder);
        });

        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Portal:SeedAdmins"] = $"seed-username;{SeedAdminSub}",
                ["Weather:ReportCacheSeconds"] =
                    _reportCacheSeconds.ToString(CultureInfo.InvariantCulture),
            }));
    }

    /// <summary>Seeds the weather registry row once per factory instance.
    /// Called explicitly — these factories are constructed per test, not
    /// shared as class fixtures, because the suites script handler and clock
    /// state per scenario. Idempotent by key: Program's registry-seed
    /// hosted service runs at host start (during the Services access here)
    /// and may already have inserted an ENABLED weather row, so this method
    /// aligns the row to the factory's constructor intent instead of
    /// skipping when it exists.</summary>
    public async Task InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();

        await SubAppTestSeed.EnsureSubAppAsync(
            db,
            key: "weather",
            name: "Weather",
            route: "/weather",
            defaultRole: SubAppRole.Viewer,
            enabled: _weatherEnabled);
    }
}
