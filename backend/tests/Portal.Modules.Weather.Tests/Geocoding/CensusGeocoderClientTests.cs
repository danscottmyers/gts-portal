using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Portal.Modules.Weather;

namespace Portal.Modules.Weather.Tests.Geocoding;

/// <summary>
/// HTTP-level contract of <see cref="CensusGeocoderClient"/>: the fixed US
/// Census Geocoder query shape (encoded address, benchmark, format), the
/// coordinate mapping (Census <c>x</c>→longitude, <c>y</c>→latitude), the
/// top-5 cap, and the one-retry resilience — deliberately NO circuit
/// breaker (search is an interactive fallback, not a hot path). The primary
/// handler is a stub — requests never leave the process.
/// </summary>
public class CensusGeocoderClientTests
{
    [Fact]
    public async Task Search_builds_the_census_url_and_maps_the_top_five_matches()
    {
        // Arrange — the fixture holds SEVEN matches; the client must stop at five.
        var handler = new StubHandler((_, _) => Ok(NwsFixtures.Load("census-geocoder.json")));
        using var provider = CreateProvider(handler, out var client);

        // Act
        var locations = await client.SearchAsync("102 SE 8th St, Bentonville, AR");

        // Assert — the census query contract, as one-line-address lookup
        // against the configured base, with the address intact (spaces stay
        // percent-encoded; the address parameter is compared decoded, so the
        // assertion survives Uri's comma-encoding canonicalization).
        handler.Calls.Should().Be(1);
        handler.RequestUrls[0].Should().StartWith(
            "https://geocoder.test/geocoder/locations/onelineaddress?");

        var parameters = QueryParameters(new Uri(handler.RequestUrls[0]).Query);
        parameters.Should().BeEquivalentTo(new (string Key, string Value)[]
        {
            ("address", "102 SE 8th St, Bentonville, AR"),
            ("benchmark", "Public_AR_Current"),
            ("format", "json"),
        });

        locations.Should().HaveCount(5);

        // Census coordinates: x = longitude, y = latitude.
        locations[0].Label.Should().Be("102 SE 8th St, BENTONVILLE, AR, 72712");
        locations[0].Lon.Should().Be(-94.20812);
        locations[0].Lat.Should().Be(36.37285);

        // The fifth match, in feed order — the sixth and seventh stay behind.
        locations[4].Label.Should().Be("1400 SE Walton Blvd, BENTONVILLE, AR, 72712");
        locations[4].Lon.Should().Be(-94.19798);
        locations[4].Lat.Should().Be(36.34487);
    }

    [Fact]
    public async Task Empty_match_list_returns_an_empty_collection()
    {
        // Arrange — Census answers 200 with an empty addressMatches array
        // when nothing geocodes; that is a success, not an error.
        var handler = new StubHandler((_, _) => Ok("""{"result": {"addressMatches": []}}"""));
        using var provider = CreateProvider(handler, out var client);

        // Act
        var locations = await client.SearchAsync("nowhere at all");

        // Assert
        locations.Should().BeEmpty();
    }

    [Fact]
    public void Missing_result_member_fails_loudly()
    {
        // Arrange — a 200 body without the result block is an upstream
        // contract violation, surfaced rather than silently emptied.
        var handler = new StubHandler((_, _) => Ok("{}"));
        using var provider = CreateProvider(handler, out var client);

        // Act + Assert
        FluentActions.Awaiting(() => client.SearchAsync("anything"))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*'result'*");
    }

    [Fact]
    public async Task Transient_failures_are_retried_once()
    {
        // Arrange — first attempt 500, second the fixture: one retry.
        var handler = new StubHandler((_, call) => call == 0
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Ok(NwsFixtures.Load("census-geocoder.json")));
        using var provider = CreateProvider(handler, out var client);

        // Act
        var locations = await client.SearchAsync("Bentonville");

        // Assert
        handler.Calls.Should().Be(2, "the single retry turns a transient blip into a success");
        locations.Should().HaveCount(5);
    }

    [Fact]
    public async Task Upstream_timeout_cancellation_propagates_without_a_retry()
    {
        // Arrange — an OCE bound to a foreign (linked-timeout-shaped) token:
        // not transient per the retry predicate, so it passes through for the
        // weather service to classify as an upstream failure.
        using var upstreamCts = new CancellationTokenSource();
        var handler = new StubHandler((_, _) =>
            throw new OperationCanceledException(upstreamCts.Token));
        using var provider = CreateProvider(handler, out var client);

        // Act + Assert — the exception reaches the caller untouched, and the
        // single attempt was not retried.
        await FluentActions.Awaiting(() => client.SearchAsync("Bentonville"))
            .Should().ThrowAsync<OperationCanceledException>();
        handler.Calls.Should().Be(1);
    }

    // -- helpers -----------------------------------------------------------

    /// <summary>Decodes a query string into (key, value) pairs, in order.</summary>
    private static IEnumerable<(string Key, string Value)> QueryParameters(string query) =>
        query.TrimStart('?').Split('&').Select(pair =>
        {
            var separator = pair.IndexOf('=');
            return (
                Key: pair[..separator],
                Value: Uri.UnescapeDataString(pair[(separator + 1)..]));
        });

    private static ServiceProvider CreateProvider(
        StubHandler handler, out CensusGeocoderClient client)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(CensusGeocoderClient.HttpClientName)
            .AddGeocoderResilience()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        var provider = services.BuildServiceProvider();
        var httpClient = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(CensusGeocoderClient.HttpClientName);
        client = new CensusGeocoderClient(
            httpClient,
            Options.Create(new WeatherOptions
            {
                GeocoderBaseUrl = "https://geocoder.test",
                GeocoderTimeoutSeconds = 0,
            }));
        return provider;
    }

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    /// <summary>Primary-handler stub: records every request and answers from
    /// a delegate. Requests never touch a network.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public List<string> RequestUrls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = Calls++;
            RequestUrls.Add(request.RequestUri!.ToString());
            return Task.FromResult(responder(request, call));
        }
    }
}
