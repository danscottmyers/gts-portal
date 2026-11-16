using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Portal.Modules.Weather.Nws;

namespace Portal.Modules.Weather.Tests.Nws;

/// <summary>
/// HTTP-level contract of <see cref="NwsClient"/>: the NWS-mandated
/// User-Agent on every request (and the loud failure when unconfigured),
/// invariant 4-decimal coordinate formatting, and the Polly resilience chain
/// (one retry, then circuit breaker). The primary handler is a stub —
/// requests never leave the process. Split from the mapping tests: HTTP
/// behavior and mapping are two different contracts.
/// </summary>
public class NwsClientHttpBehaviorTests
{
    private const string UserAgent = "GTS-Portal-Weather/0.1 (test; contact@example.gov)";

    [Fact]
    public async Task Every_request_carries_the_configured_user_agent()
    {
        // Arrange — NWS API policy: an identifying User-Agent on EVERY
        // request, from config Weather:NwsUserAgent.
        var handler = new StubHandler((_, _) => Ok(NwsFixtures.Load("nws-points.json")));
        using var provider = CreateResilienceProvider(Options(), handler, out var client);

        // Act — all four upstream calls.
        await client.GetPointAsync(36.3525, -94.2188);
        await client.GetHourlyForecastAsync("gridpoints/TSA/34,84/forecast/hourly");
        await client.GetForecast12hAsync("gridpoints/TSA/34,84/forecast");
        await client.GetActiveAlertsAsync(36.3525, -94.2188);

        // Assert — every request stamped, none missed.
        handler.RequestUrls.Should().HaveCount(4);
        handler.UserAgents.Should().HaveCount(4).And.OnlyContain(ua => ua == UserAgent);
    }

    [Fact]
    public async Task Unconfigured_user_agent_fails_loudly_at_first_use()
    {
        // Arrange — the identifying User-Agent is mandatory, so an empty
        // config value is a configuration error surfaced at first use rather
        // than silent unidentified traffic that NWS starts rejecting later.
        var handler = new StubHandler((_, _) => Ok(NwsFixtures.Load("nws-points.json")));
        using var provider = CreateResilienceProvider(Options(userAgent: ""), handler, out var client);

        // Act + Assert — the failure is the configuration, and no request
        // reaches the (stub) network.
        await FluentActions.Awaiting(() => client.GetPointAsync(36.3525, -94.2188))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*NwsUserAgent*not configured*");
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Coordinate_requests_round_to_four_decimals_and_parse_the_points_response()
    {
        // Arrange
        var handler = new StubHandler((request, _) =>
            request.RequestUri!.PathAndQuery.Contains("/alerts/active")
                ? Ok(NwsFixtures.Load("nws-alerts.json"))
                : Ok(NwsFixtures.Load("nws-points.json")));
        using var provider = CreateResilienceProvider(Options(), handler, out var client);

        // Act — fractional coordinates beyond the 4th decimal.
        var points = await client.GetPointAsync(36.352543, -94.218751);
        var alerts = await client.GetActiveAlertsAsync(36.352543, -94.218751);

        // Assert — invariant dot-decimal, trailing digits dropped.
        handler.RequestUrls[0].Should().Be("https://nws.test/points/36.3525,-94.2188");
        handler.RequestUrls[1].Should().Be("https://nws.test/alerts/active?point=36.3525,-94.2188");

        // The points response maps to the gridpoint feeds and place label.
        points.ForecastUrl.Should().Be("https://api.weather.gov/gridpoints/TSA/34,84/forecast");
        points.ForecastHourlyUrl.Should().Be("https://api.weather.gov/gridpoints/TSA/34,84/forecast/hourly");
        points.City.Should().Be("Bentonville");
        points.State.Should().Be("AR");

        alerts.Should().HaveCount(4);
        alerts[0].Event.Should().Be("Severe Thunderstorm Warning");
        alerts[0].Expires.Should().Be(new DateTimeOffset(2026, 11, 16, 20, 15, 0, TimeSpan.FromHours(-6)));
    }

    [Fact]
    public async Task Transient_failures_are_retried_once()
    {
        // Arrange — first response 500, second the fixture: the Polly chain
        // on the named client must turn a transient blip into a success.
        var handler = new StubHandler((_, call) => call == 0
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Ok(NwsFixtures.Load("nws-hourly.json")));
        using var provider = CreateResilienceProvider(Options(), handler, out var client);

        // Act
        var hourly = await client.GetHourlyForecastAsync("gridpoints/TSA/34,84/forecast/hourly");

        // Assert — exactly one retry happened, and the retry succeeded.
        hourly.Periods.Should().HaveCount(10);
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Circuit_breaker_opens_after_repeated_failures()
    {
        // Arrange — every upstream call fails transiently. With the retry
        // masked inside, three failed REQUESTS trip the breaker (threshold 3).
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var provider = CreateResilienceProvider(Options(), handler, out var client);

        // Act + Assert — three failing requests, each retried once.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await FluentActions.Awaiting(() => client.GetPointAsync(36.3525, -94.2188))
                .Should().ThrowAsync<HttpRequestException>();
        }

        handler.Calls.Should().Be(6, "each failed request makes two attempts (one retry)");

        // The circuit is now open: the next request fails fast with a broken
        // circuit — WITHOUT reaching the handler at all.
        await FluentActions.Awaiting(() => client.GetPointAsync(36.3525, -94.2188))
            .Should().ThrowAsync<BrokenCircuitException>();
        handler.Calls.Should().Be(6, "an open circuit short-circuits before the handler");
    }

    // -- helpers -----------------------------------------------------------

    private static WeatherOptions Options(string userAgent = UserAgent) => new()
    {
        BaseUrl = "https://nws.test",
        NwsUserAgent = userAgent,
        TimeoutSeconds = 0,
    };

    /// <summary>Wires the production registration path: a named HttpClient
    /// with <see cref="NwsResilience.AddResilience"/> over the stub handler.</summary>
    private static ServiceProvider CreateResilienceProvider(
        WeatherOptions options, StubHandler handler, out NwsClient client)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(NwsClient.HttpClientName)
            .AddResilience()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        var provider = services.BuildServiceProvider();
        var httpClient = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(NwsClient.HttpClientName);
        client = new NwsClient(
            httpClient,
            Microsoft.Extensions.Options.Options.Create(options),
            FakeClock.At("2026-11-16T19:45:00Z"));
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

        /// <summary>Per-request User-Agent values, joined back into one string
        /// ("product comment") for easy comparison with the configured value.</summary>
        public List<string> UserAgents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = Calls++;
            RequestUrls.Add(request.RequestUri!.ToString());
            UserAgents.Add(string.Join(" ", request.Headers.UserAgent.Select(value => value.ToString())));
            return Task.FromResult(responder(request, call));
        }
    }
}
