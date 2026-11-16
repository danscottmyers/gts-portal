using System.Net;
using System.Text.Json;
using FluentAssertions;
using Portal.Api.Tests.Auth;
using Portal.Api.Tests.Middleware;
using Portal.Modules.Weather.Tests;

namespace Portal.Api.Tests.Integration;

/// <summary>
/// <c>GET /api/v1/weather/today</c> and <c>GET /api/v1/weather/search</c>
/// over the real pipeline (no Docker): envelope shapes, validation, the
/// non-US mapping, the upstream-failure → 502 contract, stale-serve from the
/// last-good cache, cache behavior, the upstream-timeout mapping and the
/// per-sub-app role policy's 403. All upstream responses come from the
/// recorded fixtures via stub handlers; "now" is pinned by the factory's
/// <see cref="TestClock"/> so fixture-derived values are deterministic.
/// </summary>
public class WeatherTodayEndpointTests
{
    /// <summary>The clock's pinned instant: 13:45 CST, mid-afternoon on the
    /// fixture feed's local day — the shared "normal day" scenario.</summary>
    private const string PinnedNow = "2026-11-16T19:45:00Z";

    [Fact]
    public async Task Authenticated_report_returns_the_full_envelope_payload()
    {
        // Arrange
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert — envelope + version header.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(EnvelopeTests.TimestampPattern);

        // Assert — the report payload (fixture values at the pinned clock).
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("locationLabel").GetString().Should().Be("Bentonville, AR");

        // observedAt is the pinned clock instant — serialized with the
        // invariant .fffZ instant format even though the milliseconds are
        // zero (the default System.Text.Json writer would drop the fraction).
        data.GetProperty("observedAt").GetString().Should().Be("2026-11-16T19:45:00.000Z");

        var current = data.GetProperty("current");
        current.GetProperty("tempF").GetInt32().Should().Be(57);
        current.GetProperty("condition").GetString().Should().Be("Mostly Sunny");
        current.GetProperty("icon").GetString()
            .Should().Be("https://api.weather.gov/icons/land/day/sct?size=medium");

        var today = data.GetProperty("today");
        today.GetProperty("highF").GetInt32().Should().Be(64);
        today.GetProperty("lowF").GetInt32().Should().Be(54);
        today.GetProperty("precipChancePct").GetInt32().Should().Be(70);
        today.GetProperty("shortForecast").GetString().Should().Be("Mostly Sunny");
        today.GetProperty("detailedForecast").GetString().Should().Contain("Showers and thunderstorms likely");

        var hourly = data.GetProperty("hourly");
        hourly.GetArrayLength().Should().Be(7);
        hourly[0].GetProperty("time").GetString().Should().Be("2026-11-16T19:00:00.000Z");
        hourly[0].GetProperty("tempF").GetInt32().Should().Be(57);
        hourly[0].GetProperty("precipChancePct").GetInt32().Should().Be(10);
        hourly[0].GetProperty("condition").GetString().Should().Be("Mostly Sunny");
        hourly[6].GetProperty("time").GetString().Should().Be("2026-11-17T01:00:00.000Z");
        hourly[6].GetProperty("tempF").GetInt32().Should().Be(54);

        data.GetProperty("isTomorrow").GetBoolean().Should().BeFalse();

        var alerts = data.GetProperty("alerts");
        alerts.GetArrayLength().Should().Be(2);
        alerts[0].GetProperty("severity").GetString().Should().Be("Severe");
        alerts[0].GetProperty("title").GetString().Should().Be("Severe Thunderstorm Warning");
        alerts[1].GetProperty("title").GetString().Should().Be("Special Weather Statement");
    }

    [Fact]
    public async Task Latitude_out_of_range_gets_the_validation_envelope_without_touching_the_upstream()
    {
        // Arrange
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/today?lat=91&lon=-94.21");

        // Assert — 400 VALIDATION_ERROR naming the offending field.
        await AssertValidationError(response, expectedField: "lat");
        factory.Nws.Calls.Should().Be(0, "validation runs before any upstream call");
    }

    [Fact]
    public async Task Longitude_out_of_range_gets_the_validation_envelope()
    {
        // Arrange
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/today?lat=36.35&lon=-181");

        // Assert
        await AssertValidationError(response, expectedField: "lon");
    }

    [Fact]
    public async Task Non_numeric_coordinates_get_the_validation_envelope()
    {
        // Arrange — the endpoint binds lat/lon as strings and parses them
        // itself, so an unparseable value is a VALIDATION_ERROR envelope
        // rather than the framework's bare 400.
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/today?lat=north&lon=-94.21");

        // Assert
        await AssertValidationError(response, expectedField: "lat");
    }

    [Fact]
    public async Task Missing_coordinates_get_the_validation_envelope()
    {
        // Arrange
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act — lon supplied, lat absent entirely.
        var response = await client.GetAsync("/api/v1/weather/today?lon=-94.21");

        // Assert
        await AssertValidationError(response, expectedField: "lat");
    }

    [Fact]
    public async Task Points_404_is_answered_with_the_non_us_envelope()
    {
        // Arrange — NWS answers 404 for coordinates outside the U.S.; only
        // the POINTS call maps that way (a feed 404 is an upstream failure).
        using var factory = await NewFactoryAsync();
        factory.Nws.RespondWith(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/today?lat=48.85&lon=2.35");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("DOMAIN_UNSUPPORTED_LOCATION");
        error.GetProperty("message").GetString()
            .Should().Be("Weather is available for U.S. locations only.");

        // A 404 is not transient: answered on the first attempt, no retry.
        factory.Nws.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Upstream_failure_without_a_cached_report_returns_the_502_envelope()
    {
        // Arrange — every upstream call fails transiently (each retried once
        // by the module's resilience before the failure surfaces).
        using var factory = await NewFactoryAsync();
        factory.Nws.RespondWith(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert — the safe customer message, never upstream details.
        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("UPSTREAM_UNAVAILABLE");
        error.GetProperty("message").GetString().Should().Be(
            "We're having trouble connecting to our services. Please try again in a moment.");
        error.TryGetProperty("details", out _).Should().BeFalse();

        // Points failed: one request plus its single retry.
        factory.Nws.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Upstream_timeout_cancellation_maps_to_the_502_envelope_not_a_500()
    {
        // Arrange — the stub throws an OCE bound to a FOREIGN token, exactly
        // the linked-token timeout shape NwsClient produces (Task 8 decision
        // log): not a client disconnect, so it must become the upstream
        // failure path — never the unhandled-500 middleware.
        using var factory = await NewFactoryAsync();
        using var upstreamCts = new CancellationTokenSource();
        factory.Nws.RespondWith(_ => throw new OperationCanceledException(upstreamCts.Token));
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("UPSTREAM_UNAVAILABLE");

        factory.Nws.Calls.Should().Be(1, "cancellation is not retried");
    }

    [Fact]
    public async Task Upstream_failure_after_a_successful_call_serves_the_last_good_report()
    {
        // Arrange — fresh-report caching is disabled so the second call must
        // go upstream; the last-good entry (24h) is what survives.
        using var factory = await NewFactoryAsync(reportCacheSeconds: 0);
        var client = AuthenticatedClient(factory);

        var first = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstObservedAt = await ExtractObservedAt(first);
        firstObservedAt.Should().Be("2026-11-16T19:45:00.000Z");

        // The clock moves on; the upstream then goes dark.
        factory.Clock.Set("2026-11-16T19:47:00Z");
        factory.Nws.RespondWith(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // Act
        var second = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert — still 200, still the ORIGINAL observedAt: the timestamp is
        // the "as of" marker of the cached report (no separate stale flag).
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ExtractObservedAt(second)).Should().Be(firstObservedAt);

        var body = await second.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("data").GetProperty("locationLabel").GetString()
            .Should().Be("Bentonville, AR", "the whole last-good payload, not just the timestamp");
    }

    [Fact]
    public async Task A_recovered_upstream_replaces_the_stale_report_with_fresh_data()
    {
        // Arrange — success, outage, recovery: the call AFTER the upstream
        // recovers must go back upstream and produce fresh data, not keep
        // serving the last-good report.
        using var factory = await NewFactoryAsync(reportCacheSeconds: 0);
        var client = AuthenticatedClient(factory);

        var first = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");
        (await ExtractObservedAt(first)).Should().Be("2026-11-16T19:45:00.000Z");

        factory.Clock.Set("2026-11-16T19:47:00Z");
        factory.Nws.RespondWith(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var stale = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");
        stale.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ExtractObservedAt(stale)).Should().Be("2026-11-16T19:45:00.000Z",
            "the outage is served from the last-good entry");
        var callsAfterStale = factory.Nws.Calls;

        // Act — the upstream recovers; the stub returns to the fixtures.
        factory.Nws.UseFixtures();
        var fresh = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert — real upstream traffic again, and a report built at the
        // advanced clock: a NEW observedAt, not the stale one.
        fresh.StatusCode.Should().Be(HttpStatusCode.OK);
        factory.Nws.Calls.Should().BeGreaterThan(callsAfterStale,
            "recovery must hit the upstream again, not the cache");
        (await ExtractObservedAt(fresh)).Should().Be("2026-11-16T19:47:00.000Z");

        var body = await fresh.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("data").GetProperty("current")
            .GetProperty("tempF").GetInt32().Should().Be(57, "live fixture data, not the cached report");
    }

    [Fact]
    public async Task An_expired_last_good_report_stops_serving_and_answers_502()
    {
        // Arrange — fresh-report caching disabled, so the last-good entry
        // (24h) is the only artifact. Advance the clock past ITS horizon,
        // then fail the upstream: nothing cached is servable any more.
        using var factory = await NewFactoryAsync(reportCacheSeconds: 0);
        var client = AuthenticatedClient(factory);

        var first = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        factory.Clock.Set("2026-11-17T19:46:00Z"); // 24h1m after the successful call
        factory.Nws.RespondWith(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // Act
        var second = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert — the stale-serve contract has a horizon: past it the
        // endpoint answers 502 rather than presenting a day-old report as
        // "today".
        second.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        var body = await second.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("UPSTREAM_UNAVAILABLE");
    }

    [Fact]
    public async Task Second_identical_call_performs_no_upstream_http_calls()
    {
        // Arrange
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act — two identical calls inside the fresh-cache window.
        var first = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");
        var callsAfterFirst = factory.Nws.Calls;
        var second = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        callsAfterFirst.Should().Be(4, "point, hourly, 12h and alerts on a cold cache");
        factory.Nws.Calls.Should().Be(callsAfterFirst,
            "the assembled report is cached for the fresh window — zero further upstream calls");

        // The cached report object is served unchanged, observedAt included.
        (await ExtractObservedAt(first)).Should().Be(await ExtractObservedAt(second));
    }

    [Fact]
    public async Task Coordinates_rounded_to_four_decimals_share_one_cache_entry()
    {
        // Arrange — the cache key is the ROUNDED coordinate pair, the same
        // precision the NWS points request uses: coordinate noise from the
        // device must not fragment the cache.
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act — two calls whose coordinates differ beyond the 4th decimal.
        var first = await client.GetAsync("/api/v1/weather/today?lat=36.352543&lon=-94.218751");
        var callsAfterFirst = factory.Nws.Calls;
        var second = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        callsAfterFirst.Should().Be(4);
        factory.Nws.Calls.Should().Be(callsAfterFirst,
            "both requests round to 36.3525,-94.2188 — one cache entry");
    }

    // -- helpers -----------------------------------------------------------

    /// <summary>Convenience: a factory with the weather sub-app enabled,
    /// seeded and ready; disposed by the caller.</summary>
    private static async Task<WeatherPortalApiFactory> NewFactoryAsync(int reportCacheSeconds = 600)
    {
        var factory = new WeatherPortalApiFactory(reportCacheSeconds: reportCacheSeconds);
        await factory.InitializeAsync();
        return factory;
    }

    private static HttpClient AuthenticatedClient(WeatherPortalApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "weather-user");
        return client;
    }

    private static async Task<string> ExtractObservedAt(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("data").GetProperty("observedAt").GetString()!;
    }

    private static async Task AssertValidationError(HttpResponseMessage response, string expectedField)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");
        error.GetProperty("details").EnumerateArray()
            .Select(entry => entry.GetProperty("field").GetString())
            .Should().Contain(expectedField);
    }
}

/// <summary>
/// <c>GET /api/v1/weather/search</c>: the Census Geocoder proxy's happy
/// path, the top-5 cap, empty results, validation and the upstream failure.
/// </summary>
public class WeatherSearchEndpointTests
{
    [Fact]
    public async Task Search_returns_the_top_five_matches_with_census_coordinates()
    {
        // Arrange — the fixture holds seven matches; the endpoint returns five.
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync(
            $"/api/v1/weather/search?q={Uri.EscapeDataString("102 SE 8th St, Bentonville, AR")}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        data.ValueKind.Should().Be(JsonValueKind.Array);
        data.GetArrayLength().Should().Be(5);

        // Census x → lon, y → lat.
        data[0].GetProperty("label").GetString().Should().Be("102 SE 8th St, BENTONVILLE, AR, 72712");
        data[0].GetProperty("lat").GetDouble().Should().Be(36.37285);
        data[0].GetProperty("lon").GetDouble().Should().Be(-94.20812);

        data[4].GetProperty("label").GetString().Should().Be("1400 SE Walton Blvd, BENTONVILLE, AR, 72712");
        data[4].GetProperty("lat").GetDouble().Should().Be(36.34487);
        data[4].GetProperty("lon").GetDouble().Should().Be(-94.19798);

        document.RootElement.GetProperty("meta").GetProperty("version").GetString().Should().Be("v1");
    }

    [Fact]
    public async Task Blank_query_gets_the_validation_envelope()
    {
        // Arrange — blank after trim counts as missing.
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act
        var blank = await client.GetAsync("/api/v1/weather/search?q=");
        var whitespace = await client.GetAsync($"/api/v1/weather/search?q={Uri.EscapeDataString("   ")}");

        // Assert
        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        whitespace.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await blank.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");
        error.GetProperty("details").EnumerateArray()
            .Should().Contain(entry => entry.GetProperty("field").GetString() == "q");

        factory.Geocoder.Calls.Should().Be(0, "validation runs before the upstream call");
    }

    [Fact]
    public async Task No_matches_return_an_empty_array()
    {
        // Arrange — Census answered with zero matches: a success, not an error.
        using var factory = await NewFactoryAsync();
        factory.Geocoder.RespondWith(_ => StubResponse.Ok("""{"result": {"addressMatches": []}}"""));
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/search?q=middle%20of%20nowhere");

        // Assert — data is an empty JSON array, never null.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        data.ValueKind.Should().Be(JsonValueKind.Array);
        data.GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Geocoder_upstream_failure_returns_the_502_envelope()
    {
        // Arrange
        using var factory = await NewFactoryAsync();
        factory.Geocoder.RespondWith(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var client = AuthenticatedClient(factory);

        // Act
        var response = await client.GetAsync("/api/v1/weather/search?q=Bentonville");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("UPSTREAM_UNAVAILABLE");
        error.GetProperty("message").GetString().Should().Be(
            "We're having trouble connecting to our services. Please try again in a moment.");

        // Search must never touch the NWS client.
        factory.Nws.Calls.Should().Be(0);
    }

    // -- helpers -----------------------------------------------------------

    private static async Task<WeatherPortalApiFactory> NewFactoryAsync()
    {
        var factory = new WeatherPortalApiFactory();
        await factory.InitializeAsync();
        return factory;
    }

    private static HttpClient AuthenticatedClient(WeatherPortalApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "weather-user");
        return client;
    }
}

/// <summary>
/// The per-sub-app role policy is applied on the weather ROUTE GROUP, so it
/// gates both endpoints structurally: an unauthenticated caller is answered
/// by the 401 challenge envelope, and with the weather sub-app DISABLED an
/// ordinary authenticated user is denied with the 403 envelope — while the
/// synthetic seed-admin grant still passes (bootstrap admins administer the
/// portal regardless of registry state).
/// </summary>
public class WeatherAuthorizationEndpointTests
{
    [Fact]
    public async Task Unauthenticated_calls_to_both_endpoints_get_the_401_envelope()
    {
        // Arrange — no auth headers at all: the group policy's
        // RequireAuthenticatedUser gates both routes, and the challenge is
        // written by the real JwtBearer envelope writer.
        using var factory = await NewFactoryAsync();
        var client = factory.CreateClient();

        // Act
        var today = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");
        var search = await client.GetAsync("/api/v1/weather/search?q=Bentonville");

        // Assert
        today.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        search.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        today.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        var body = await today.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("AUTH_UNAUTHENTICATED");
        error.GetProperty("message").GetString()
            .Should().Be("Please check your login credentials and try again.");

        factory.Nws.Calls.Should().Be(0, "the challenge precedes any endpoint logic");
    }

    [Fact]
    public async Task Disabled_weather_sub_app_gets_the_403_envelope_on_both_endpoints()
    {
        // Arrange
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory);

        // Act
        var today = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");
        var search = await client.GetAsync("/api/v1/weather/search?q=Bentonville");

        // Assert
        today.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        search.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        today.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        var body = await today.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("AUTH_PERMISSION_DENIED");
        error.GetProperty("message").GetString()
            .Should().Be("You don't have permission to access this.");

        factory.Nws.Calls.Should().Be(0, "authorization fails before any upstream call");
    }

    [Fact]
    public async Task Seed_admin_still_passes_when_the_sub_app_is_disabled()
    {
        // Arrange — the seed-admin sub bypasses the disabled check (Task 6
        // decision log): the policy lets them through and the endpoint runs.
        using var factory = await NewFactoryAsync();
        var client = AuthenticatedClient(factory, sub: WeatherPortalApiFactory.SeedAdminSub);

        // Act
        var today = await client.GetAsync("/api/v1/weather/today?lat=36.3525&lon=-94.2188");

        // Assert — one assertion is all this needs: the grant works.
        today.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // -- helpers -----------------------------------------------------------

    private static async Task<WeatherPortalApiFactory> NewFactoryAsync()
    {
        var factory = new WeatherPortalApiFactory(weatherEnabled: false);
        await factory.InitializeAsync();
        return factory;
    }

    private static HttpClient AuthenticatedClient(
        WeatherPortalApiFactory factory, string sub = "weather-user")
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, sub);
        return client;
    }
}
