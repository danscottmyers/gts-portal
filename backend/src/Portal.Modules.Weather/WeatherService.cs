using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Portal.Modules.Weather.Nws;
using Portal.Modules.Weather.Time;
using Portal.Modules.Weather.TodayReport;

namespace Portal.Modules.Weather;

/// <summary>
/// The outcome of <see cref="WeatherService.GetTodayReportAsync"/>.
/// <see cref="WeatherTodaySuccess"/> covers BOTH the fresh-assembled report
/// and the last-good report served after an upstream failure — the
/// <c>observedAt</c> timestamp is the "as of" marker that tells them apart
/// (design.md §7), so the endpoint does not need a separate stale flag.
/// </summary>
public abstract record WeatherTodayResult;

/// <summary>A report to return as-is (freshly built or served from cache).</summary>
public sealed record WeatherTodaySuccess(TodayWeatherReport Report) : WeatherTodayResult;

/// <summary>NWS answered 404 for the point resolution — outside the U.S. (design.md §9).</summary>
public sealed record WeatherTodayUnsupportedLocation : WeatherTodayResult;

/// <summary>The upstream failed and no last-good report exists for the location.</summary>
public sealed record WeatherTodayUpstreamUnavailable : WeatherTodayResult;

/// <summary>The outcome of <see cref="WeatherService.SearchAsync"/>.</summary>
public abstract record WeatherSearchResult;

/// <summary>The geocoder's candidate locations, possibly empty.</summary>
public sealed record WeatherSearchSuccess(IReadOnlyList<GeocodedLocation> Locations)
    : WeatherSearchResult;

/// <summary>The geocoder failed and there is nothing safe to serve instead.</summary>
public sealed record WeatherSearchUpstreamUnavailable : WeatherSearchResult;

/// <summary>
/// The weather sub-app's request-facing service: cache-first orchestration of
/// the NWS calls and the Census Geocoder proxy (design.md §7 resilience).
///
/// Caching (design.md §7: point→gridpoint 24h, forecasts 10 min):
/// <list type="bullet">
/// <item>The point→grid resolution is cached 24 h, keyed by the ROUNDED
/// coordinate pair (the same 4-decimal rounding the NWS points request
/// uses — coordinate noise from the device must not fragment the cache).</item>
/// <item>The ASSEMBLED <see cref="TodayWeatherReport"/> is cached
/// <see cref="WeatherOptions.ReportCacheSeconds"/> (default 10 min), keyed by
/// the rounded coordinates (a 1:1 proxy for the gridpoint). Chosen over three
/// per-feed caches because the report is the response: a cache hit then
/// returns the SAME object — including its <c>observedAt</c> — so the "as
/// of" marker stays anchored to the moment the data was fetched instead of
/// drifting to every rebuild. A zero value disables the fresh entry entirely.</item>
/// <item>The last successful report per location is kept 24 h ("last-good").
/// When a fresh-cache miss meets an upstream failure it is served with its
/// original <c>observedAt</c> — but only while it is younger than
/// <see cref="LastGoodMaxAge"/>, evaluated against the <c>IClock</c>: a
/// "today" report older than a day is no longer served, and past that
/// horizon the endpoint answers 502. Never written back into the fresh
/// cache: the next request retries upstream, so recovery is immediate.</item>
/// </list>
///
/// Failure classification (Task 8 decision log): an
/// <see cref="OperationCanceledException"/> bound to the caller's token — or
/// arriving after the request aborted — is a client disconnect and
/// PROPAGATES to <c>GlobalErrorMiddleware</c>'s carve-out; any other
/// cancellation is the upstream path's linked-token timeout and counts as an
/// upstream failure, as does any other exception the upstream fetch and
/// payload parsing throw (network, status, breaker-open, malformed bodies).
/// Everything that is OUR code — report assembly and the cache writes — sits
/// outside the classified region, so a module bug surfaces as a 500, not a
/// fake "NWS unavailable" 502.
/// </summary>
public sealed class WeatherService(
    NwsClient nwsClient,
    CensusGeocoderClient geocoder,
    IMemoryCache cache,
    IOptions<WeatherOptions> options,
    IClock clock,
    ILogger<WeatherService> logger)
{
    private const string KeyPrefix = "Portal.Weather";

    /// <summary>Point→gridpoint resolution lifetime (design.md §7: 24h).</summary>
    private static readonly TimeSpan PointCacheLifetime = TimeSpan.FromHours(24);

    /// <summary>How old a last-good report may be and still be served — the
    /// stale-serve horizon, evaluated against the <c>IClock</c> at serve time
    /// (the cache entry's own real-time TTL is the memory bound; tests wind
    /// the clock, which cannot move the cache's clock).</summary>
    private static readonly TimeSpan LastGoodMaxAge = TimeSpan.FromHours(24);

    /// <summary>Last-good report cache lifetime — the memory bound matching
    /// <see cref="LastGoodMaxAge"/>.</summary>
    private static readonly TimeSpan LastGoodCacheLifetime = TimeSpan.FromHours(24);

    private readonly NwsClient _nwsClient = nwsClient;
    private readonly CensusGeocoderClient _geocoder = geocoder;
    private readonly IMemoryCache _cache = cache;
    private readonly WeatherOptions _options = options.Value;
    private readonly IClock _clock = clock;
    private readonly ILogger<WeatherService> _logger = logger;

    /// <summary>
    /// Produces the today report for a location: fresh cache → upstream
    /// (point doc via its 24 h cache, then the two forecast feeds and the
    /// alerts) → on upstream failure the last-good report, or — with none —
    /// <see cref="WeatherTodayUpstreamUnavailable"/>.
    /// </summary>
    /// <param name="latitude">Validated by the endpoint: [-90, 90].</param>
    /// <param name="longitude">Validated by the endpoint: [-180, 180].</param>
    /// <param name="cancellationToken">The request's abort token.</param>
    public async Task<WeatherTodayResult> GetTodayReportAsync(
        double latitude, double longitude, CancellationToken cancellationToken = default)
    {
        var coordinates = CoordinateKey(latitude, longitude);
        var freshCacheLifetime = TimeSpan.FromSeconds(_options.ReportCacheSeconds);

        if (_cache.TryGetValue(ReportKey(coordinates), out TodayWeatherReport? cached) &&
            cached is not null)
        {
            return new WeatherTodaySuccess(cached);
        }

        NwsPoints points;
        if (_cache.TryGetValue(PointKey(coordinates), out NwsPoints? cachedPoints) &&
            cachedPoints is not null)
        {
            points = cachedPoints;
        }
        else
        {
            try
            {
                points = await _nwsClient.GetPointAsync(latitude, longitude, cancellationToken);
            }
            catch (HttpRequestException exception) when (
                exception.StatusCode == HttpStatusCode.NotFound)
            {
                // Non-US coordinates (design.md §9): a deterministic dead end —
                // no last-good would ever apply, so answer 422 directly.
                _logger.LogInformation(
                    exception,
                    "NWS resolved no gridpoint for {Coordinates} — location outside the U.S.",
                    coordinates);
                return new WeatherTodayUnsupportedLocation();
            }
            catch (Exception exception) when (IsUpstreamFailure(exception, cancellationToken))
            {
                return ServeLastGoodOrFail(coordinates, exception);
            }

            _cache.Set(PointKey(coordinates), points, PointCacheLifetime);
        }

        NwsForecast hourly;
        NwsForecast forecast12h;
        IReadOnlyList<NwsAlert> alerts;
        try
        {
            // HTTP calls AND payload parsing — parsing is the upstream's
            // contract (an InvalidOperationException/JsonException from a
            // malformed body is an upstream failure), so it stays classified.
            hourly = await _nwsClient.GetHourlyForecastAsync(
                points.ForecastHourlyUrl, cancellationToken);
            forecast12h = await _nwsClient.GetForecast12hAsync(
                points.ForecastUrl, cancellationToken);
            alerts = await _nwsClient.GetActiveAlertsAsync(
                latitude, longitude, cancellationToken);
        }
        catch (Exception exception) when (IsUpstreamFailure(exception, cancellationToken))
        {
            return ServeLastGoodOrFail(coordinates, exception);
        }

        // Report assembly is OUR code, not the upstream's: a mapping bug must
        // surface as a 500 INTERNAL_ERROR, not masquerade as an "NWS
        // unavailable" 502 that stale-serves on top — the same hazard class as
        // the cache-write misclassification documented below.
        var report = _nwsClient.BuildTodayReport(points, hourly, forecast12h, alerts);

        // Reached only when the upstream path succeeded. The cache writes sit
        // OUTSIDE the failure classifier on purpose: a cache failure is our
        // bug, not the upstream's, and must surface as a 500 rather than
        // masquerade as an upstream 502. A zero fresh TTL means fresh caching
        // is disabled — nothing is written; the last-good entry still is.
        if (freshCacheLifetime > TimeSpan.Zero)
        {
            _cache.Set(ReportKey(coordinates), report, freshCacheLifetime);
        }

        _cache.Set(LastGoodKey(coordinates), report, LastGoodCacheLifetime);

        return new WeatherTodaySuccess(report);
    }

    /// <summary>
    /// Proxies the US Census Geocoder for the location search. An empty
    /// result set is a success; only the upstream failing yields
    /// <see cref="WeatherSearchUpstreamUnavailable"/>.
    /// </summary>
    /// <param name="query">The trimmed, non-empty address line (validated by
    /// the endpoint).</param>
    /// <param name="cancellationToken">The request's abort token.</param>
    public async Task<WeatherSearchResult> SearchAsync(
        string query, CancellationToken cancellationToken = default)
    {
        try
        {
            var locations = await _geocoder.SearchAsync(query, cancellationToken);
            return new WeatherSearchSuccess(locations);
        }
        catch (Exception exception) when (IsUpstreamFailure(exception, cancellationToken))
        {
            // The query itself is user input — log its length, not its value.
            _logger.LogWarning(
                exception,
                "Census Geocoder unavailable for a {QueryLength}-character search",
                query.Length);
            return new WeatherSearchUpstreamUnavailable();
        }
    }

    /// <summary>The stale-serve contract: the last successful report for the
    /// location, with its original <c>observedAt</c> as the "as of" marker —
    /// while it is still younger than <see cref="LastGoodMaxAge"/> — or the
    /// upstream-unavailable outcome when nothing servable is cached.</summary>
    private WeatherTodayResult ServeLastGoodOrFail(string coordinates, Exception failure)
    {
        if (_cache.TryGetValue(LastGoodKey(coordinates), out TodayWeatherReport? lastGood) &&
            lastGood is not null &&
            _clock.UtcNow - lastGood.ObservedAt <= LastGoodMaxAge)
        {
            _logger.LogWarning(
                failure,
                "NWS unavailable for {Coordinates}; serving the last-good report observed {ObservedAt:O}",
                coordinates,
                lastGood.ObservedAt);
            return new WeatherTodaySuccess(lastGood);
        }

        _logger.LogWarning(
            failure,
            "NWS unavailable for {Coordinates} and no last-good report is cached",
            coordinates);
        return new WeatherTodayUpstreamUnavailable();
    }

    /// <summary>
    /// True when the exception is an upstream failure the service should
    /// handle: ANY non-cancellation failure (network, status, breaker-open,
    /// malformed payloads), plus cancellation that is NOT the client's own —
    /// the linked-token timeout the upstream budget produces. Cancellation
    /// bound to the request (or arriving once the request aborted) is a
    /// client disconnect and must keep propagating.
    /// </summary>
    private static bool IsUpstreamFailure(Exception exception, CancellationToken requestAborted) =>
        exception switch
        {
            OperationCanceledException canceled => !requestAborted.IsCancellationRequested &&
                canceled.CancellationToken != requestAborted,
            _ => true,
        };

    /// <summary>The cache-key coordinate pair: the same 4-decimal invariant
    /// rounding the NWS requests use, so one gridpoint is one cache entry.</summary>
    private static string CoordinateKey(double latitude, double longitude) =>
        $"{NwsClient.FormatCoordinate(latitude)},{NwsClient.FormatCoordinate(longitude)}";

    private static string PointKey(string coordinates) => $"{KeyPrefix}:points:{coordinates}";

    private static string ReportKey(string coordinates) => $"{KeyPrefix}:report:{coordinates}";

    private static string LastGoodKey(string coordinates) =>
        $"{KeyPrefix}:report:last-good:{coordinates}";
}
