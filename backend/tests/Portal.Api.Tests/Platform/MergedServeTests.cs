using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.TestHost;
using Portal.Api.Tests.Auth;

namespace Portal.Api.Tests.Platform;

/// <summary>
/// Merged-serve mode (P6M deployment standard): ONE image serves the SPA and
/// the API. Program activates the mode only when <c>{ContentRoot}/wwwroot</c>
/// exists — the container copies frontend/dist there; local dev and the
/// default test factories have no wwwroot and stay API-only. This factory
/// manufactures a wwwroot in a TEMP content root (the appsettings the
/// pipeline needs are supplied in memory, so no repo directory is touched),
/// and the tests pin the routing contract the platform depends on:
/// the SPA shell and deep links serve index.html, real files serve from
/// wwwroot, unmatched /api/* keeps the plain API 404, /health/* is never
/// answered with HTML, and the API stays fully authenticated.
/// </summary>
public class MergedServeTests : IAsyncLifetime
{
    private readonly MergedServePortalApiFactory _factory = new();

    [Fact]
    public async Task Root_serves_the_spa_shell_from_wwwroot()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync()).Should().Contain("SHELL-MARKER");
    }

    [Fact]
    public async Task A_deep_spa_route_falls_back_to_the_shell()
    {
        // Client-side routing: /weather has no backend endpoint and no file —
        // the SPA fallback answers with index.html and the router takes over.
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/weather");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync()).Should().Contain("SHELL-MARKER");
    }

    [Fact]
    public async Task A_real_file_under_wwwroot_is_served_as_a_static_file()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/assets/app.js");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("SPA-ASSET-MARKER");
    }

    [Fact]
    public async Task Unmatched_api_paths_keep_the_plain_api_404_not_the_spa_shell()
    {
        // The guard the platform contract demands: without the /api catch-all,
        // the fallback would answer a nonexistent endpoint with index.html
        // and 200 — an API client would parse HTML as data.
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/nonexistent");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");
    }

    [Fact]
    public async Task Unmatched_api_post_keeps_the_plain_api_404_too()
    {
        // The catch-all maps ALL methods, preserving API-only behavior for
        // every verb (a POST to a nonexistent API path is a 404, not HTML).
        var client = _factory.CreateClient();

        var response = await client.PostAsync("/api/v1/nonexistent", new StringContent("{}"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task The_probe_path_on_the_app_port_is_a_plain_404_never_html()
    {
        // A probe pointed at the wrong port must not be answered with a 200
        // HTML page — that would read as "ready" to a naive check.
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Host = "localhost:5000";

        var response = await client.GetAsync("/health/readiness");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task The_probe_on_the_health_port_still_answers_plain_200()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Host = "localhost:8081";

        var response = await client.GetAsync("/health/readiness");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }

    [Fact]
    public async Task The_api_stays_authenticated_in_merged_mode()
    {
        // Static files and the fallback are the public surface; every /api
        // endpoint keeps its own RequireAuthorization — anonymous /me still
        // meets the 401 envelope, not the shell.
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/me");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("error").GetProperty("code")
            .GetString().Should().Be("AUTH_UNAUTHENTICATED");
    }

    [Fact]
    public async Task The_public_config_endpoint_answers_in_merged_mode()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/config");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("data").GetProperty("clientId")
            .GetString().Should().Be("gts-portal");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();
}

/// <summary>
/// The REAL Program composition with a manufactured SPA: content root is a
/// temp directory holding <c>wwwroot/index.html</c> + <c>wwwroot/assets/</c>,
/// the config the pipeline needs is in memory, and hosted services are
/// removed (no database is touched — mirroring the anonymous factory).
/// The temp directory is removed on dispose.
/// </summary>
public sealed class MergedServePortalApiFactory : PortalApiTestFactory
{
    private readonly string _contentRoot = Path.Combine(
        Path.GetTempPath(), "gts-portal-merged-serve", Guid.NewGuid().ToString("N"));

    public MergedServePortalApiFactory()
    {
        Directory.CreateDirectory(Path.Combine(_contentRoot, "wwwroot", "assets"));
        File.WriteAllText(
            Path.Combine(_contentRoot, "wwwroot", "index.html"),
            "<!doctype html><html><body>SHELL-MARKER</body></html>");
        File.WriteAllText(
            Path.Combine(_contentRoot, "wwwroot", "assets", "app.js"),
            "// SPA-ASSET-MARKER");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(_contentRoot);
        base.ConfigureWebHost(builder);

        // No appsettings live in the temp root; everything the real pipeline
        // needs at boot is supplied here — the same keys dev appsettings and
        // the platform's config supply in their respective worlds.
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Weather:NwsUserAgent"] = "gts-portal-tests/1.0 (test; contact@example.gov)",
                ["ConnectionStrings:Portal"] = "Host=localhost;Port=5432;Database=unused;Username=unused;Password=unused",
                ["Authentication:Keycloak:Authority"] = "http://localhost:8080/realms/gts-portal-dev",
                ["Authentication:Keycloak:Audience"] = "gts-portal",
                ["Authentication:Keycloak:ClientId"] = "gts-portal",
                ["Portal:SeedAdmins"] = "",
            }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IHostedLifecycleService>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        TryDeleteContentRoot();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        TryDeleteContentRoot();
    }

    private void TryDeleteContentRoot()
    {
        try
        {
            if (Directory.Exists(_contentRoot))
            {
                Directory.Delete(_contentRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // A lingering file handle (server shutdown ordering) — the temp
            // entry dies with the OS temp cleanup; never fail a test for it.
        }
    }
}
