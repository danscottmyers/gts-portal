using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Portal.Api.Tests.Auth;

namespace Portal.Api.Tests.Platform;

/// <summary>
/// The <c>GET /api/v1/config</c> contract (P6M deployment standard: one
/// image digest serves every environment, so the SPA's OIDC authority and
/// client id arrive at RUNTIME from this public endpoint instead of being
/// baked into the built bundle). Public = fetchable before any sign-in;
/// envelope format; cacheable; answered from configuration only.
/// </summary>
public class PortalConfigEndpointsTests
{
    [Fact]
    public async Task Config_is_public_and_answers_the_oidc_values_from_configuration_in_the_envelope()
    {
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/config");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        // The dev appsettings' realm/client — the SAME values the SPA needs
        // to start a sign-in. If these ever drift from the backend's own
        // JwtBearer options the whole sign-in flow breaks, so the endpoint
        // reads the same configuration keys, not a second copy.
        data.GetProperty("authority").GetString().Should().Be("http://localhost:8080/realms/gts-portal-dev");
        data.GetProperty("clientId").GetString().Should().Be("gts-portal");

        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Config_response_is_cacheable()
    {
        // The values are stable per environment: the boot fetch may be reused
        // (a short TTL still picks up a changed realm within minutes).
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/config");

        response.Headers.CacheControl.Should().NotBeNull();
        response.Headers.CacheControl.Public.Should().BeTrue();
        response.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromSeconds(300));
    }

    [Fact]
    public async Task Config_does_not_require_authentication()
    {
        // The anonymous factory carries no token and no test scheme: reaching
        // a 200 here proves the endpoint sits OUTSIDE the API's RequireAuthorization.
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/config");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_host_booted_without_oidc_config_answers_the_safe_500_envelope()
    {
        // A deployment that forgot the Authentication:Keycloak:* keys is a
        // boot-time bug for the SPA surface: the endpoint fails LOUDLY with
        // the safe customer message instead of leaking a null authority.
        await using var factory = new OidcMisconfiguredPortalApiFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/config");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("CONFIGURATION_MISSING");
        error.GetProperty("message").GetString().Should().Be("The portal is not configured correctly. Contact your administrator.");

        // The cacheable directive is assigned on the SUCCESS path only: a
        // 500 that advertised itself cacheable would pin the failure at
        // every proxy for the whole max-age window (regression pin — the
        // review found no test guarding this).
        response.Headers.Contains("Cache-Control")
            .Should().BeFalse("an error response must not carry a cacheability directive");
    }
}

/// <summary>
/// The anonymous pipeline over a host whose Authentication:Keycloak section
/// is EMPTY — isolates the /api/v1/config misconfiguration branch. Hosted
/// services are removed (no database is touched on this path), mirroring
/// <see cref="Portal.Api.Tests.Auth.AnonymousPortalApiFactory"/>.
/// </summary>
public sealed class OidcMisconfiguredPortalApiFactory : Portal.Api.Tests.Auth.PortalApiTestFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Keycloak:Authority"] = "",
                ["Authentication:Keycloak:ClientId"] = "",
            }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IHostedLifecycleService>();
        });
    }
}
