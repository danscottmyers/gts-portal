using System.Net;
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
/// The readiness-probe contract (P6M deployment standard, Health Checks):
/// <c>/health/readiness</c> lives on the DEDICATED health port, answers with
/// NO authentication and a PLAIN response (not the API envelope), and is NOT
/// routed on the application port. The port separation here is proven at the
/// endpoint-selection layer — <c>RequireHost("*:8081")</c> filters by the
/// request's Host — which is exactly what a real two-port Kestrel run
/// exercises (the container verification curls both ports; TestServer binds
/// no sockets, so the Host header is the seam under test).
/// </summary>
public class HealthEndpointsTests
{
    [Fact]
    public async Task Readiness_on_the_health_port_answers_200_plain_with_no_auth_and_no_envelope()
    {
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Host = "localhost:8081";

        var response = await client.GetAsync("/health/readiness");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        (await response.Content.ReadAsStringAsync()).Should().Be("Healthy");
        // Probe contract: no version header, no envelope — the platform's
        // probe only needs a status code.
        response.Headers.Contains("API-Version").Should().BeFalse();
    }

    [Fact]
    public async Task Readiness_on_the_app_port_is_not_routed()
    {
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Host = "localhost:5000";

        var response = await client.GetAsync("/health/readiness");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Still not the envelope: the probe path never became an API 404.
        response.Headers.Contains("API-Version").Should().BeFalse();
    }

    [Fact]
    public async Task Health_port_requirement_follows_the_configured_port()
    {
        // HealthChecks:Port (default 8081) is the one switch the container
        // and the manifest must keep in sync with ASPNETCORE_URLS; a changed
        // port must move the endpoint, not strand it.
        await using var factory = new AlternateHealthPortPortalApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Host = "localhost:8091";

        var response = await client.GetAsync("/health/readiness");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }

    [Fact]
    public async Task Readiness_answer_works_for_any_host_on_the_health_port()
    {
        // The "*" in "*:8081" — a Kubernetes probe targets the pod IP, not
        // "localhost"; any hostname with the health port must match.
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Host = "10.244.0.7:8081";

        var response = await client.GetAsync("/health/readiness");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}

/// <summary>
/// The anonymous pipeline with <c>HealthChecks:Port</c> moved to 8091 —
/// proves the RequireHost pattern is configuration-driven, not a literal.
/// Hosted services are removed: the probe path must not touch a database
/// (mirroring the anonymous factory's no-DB posture).
/// </summary>
public sealed class AlternateHealthPortPortalApiFactory : PortalApiTestFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HealthChecks:Port"] = "8091",
            }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IHostedLifecycleService>();
        });
    }
}
