using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly;
using Portal.Modules.Weather.Time;
using Portal.Modules.Weather.TodayReport;

namespace Portal.Modules.Weather.Nws;

/// <summary>
/// Typed client over <c>api.weather.gov</c> (design.md §7: all upstream calls
/// happen in the backend). Fetches the point → grid resolution, the two
/// forecast feeds and active alerts, and maps them into
/// <see cref="TodayWeatherReport"/>.
///
/// NWS API policy requires an identifying <c>User-Agent</c> on every request;
/// the value comes from <see cref="WeatherOptions.NwsUserAgent"/>
/// (<c>Weather:NwsUserAgent</c>) and is stamped per request so it cannot be
/// dropped by shared-handler defaults.
/// </summary>
public sealed class NwsClient
{
    /// <summary>Name of the typed HttpClient this client is registered under
    /// (resilience policies attach to the named client — see
    /// <see cref="NwsResilience"/>).</summary>
    public const string HttpClientName = "nws";

    /// <summary>Label used when NWS resolved no place for the coordinates
    /// (e.g. the point's <c>relativeLocation</c> is absent) — the UI shows the
    /// location came from the user, not from reverse geocoding.</summary>
    public const string FallbackLocationLabel = "Selected location";

    /// <summary>How far past "now" a period's start may still count as the
    /// current period (the feed can begin exactly on the upcoming hour
    /// boundary). See <see cref="SelectCurrentPeriod"/>.</summary>
    internal static readonly TimeSpan CurrentPeriodGrace = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly WeatherOptions _options;
    private readonly IClock _clock;
    private readonly TodayWindowSelector _selector = new();

    public NwsClient(HttpClient httpClient, IOptions<WeatherOptions> options, IClock? clock = null)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _clock = clock ?? SystemClock.Instance;
    }

    /// <summary>Resolves coordinates to the gridpoint's forecast feeds. Latitude
    /// and longitude are rounded to 4 decimals with an invariant dot decimal,
    /// matching the NWS points endpoint's precision contract.</summary>
    public async Task<NwsPoints> GetPointAsync(
        double latitude, double longitude, CancellationToken cancellationToken = default)
    {
        var json = await SendAsync(BuildUri(
            $"points/{FormatCoordinate(latitude)},{FormatCoordinate(longitude)}"), cancellationToken);
        return ParsePoints(json);
    }

    /// <summary>Fetches the hourly forecast feed (1-hour periods) at the given URL.</summary>
    public Task<NwsForecast> GetHourlyForecastAsync(string url, CancellationToken cancellationToken = default) =>
        FetchForecastAsync(url, cancellationToken);

    /// <summary>Fetches the 12-hour forecast feed at the given URL — the source
    /// of the report's <c>detailedForecast</c> prose.</summary>
    public Task<NwsForecast> GetForecast12hAsync(string url, CancellationToken cancellationToken = default) =>
        FetchForecastAsync(url, cancellationToken);

    /// <summary>Fetches the active alerts for a point. Alerts are returned as
    /// received; expiry filtering and deduplication happen in the report
    /// mapping, which owns "now".</summary>
    public async Task<IReadOnlyList<NwsAlert>> GetActiveAlertsAsync(
        double latitude, double longitude, CancellationToken cancellationToken = default)
    {
        var json = await SendAsync(BuildUri(
            $"alerts/active?point={FormatCoordinate(latitude)},{FormatCoordinate(longitude)}"), cancellationToken);
        return ParseAlerts(json);
    }

    /// <summary>
    /// Maps the four NWS responses into the report (design.md §7 shape). Pure
    /// mapping apart from "now" (from <c>IClock</c>), so it composes the
    /// <see cref="TodayWindowSelector"/> result with the feeds and is
    /// deterministic under test.
    /// </summary>
    public TodayWeatherReport BuildTodayReport(
        NwsPoints points,
        NwsForecast hourly,
        NwsForecast forecast12h,
        IReadOnlyList<NwsAlert> alerts)
    {
        var now = NormalizeUtc(_clock.UtcNow);

        // The "today" window drives every per-day piece of the report; on a
        // late-night fetch it holds the next local day and IsTomorrow is set.
        var window = _selector.Select(hourly.Periods, now);

        var current = window.Periods.Count == 0 ? null : SelectCurrentPeriod(window.Periods, now);

        var temperatures = window.Periods.Select(p => p.TemperatureF).ToList();
        var precipChances = window.Periods.Select(p => p.ProbabilityOfPrecipitation ?? 0).ToList();

        return new TodayWeatherReport
        {
            LocationLabel = FormatLocationLabel(points),
            ObservedAt = now,
            Current = current is null
                ? null
                : new CurrentConditions
                {
                    TempF = current.TemperatureF,
                    Condition = current.ShortForecast,
                    Icon = current.Icon,
                },
            Today = new TodaySummary
            {
                HighF = temperatures.Count == 0 ? null : temperatures.Max(),
                LowF = temperatures.Count == 0 ? null : temperatures.Min(),
                // Worst-case precipitation chance for the day; 0 when the day
                // has no periods or none carries an estimate (NWS nulls).
                PrecipChancePct = precipChances.Count == 0 ? 0 : precipChances.Max(),
                ShortForecast = current?.ShortForecast,
                DetailedForecast = SelectDetailedForecast(forecast12h.Periods, window.LocalDate),
            },
            Hourly = window.Periods
                .Select(p => new HourlyPoint
                {
                    Time = p.StartTime.UtcDateTime,
                    TempF = p.TemperatureF,
                    PrecipChancePct = p.ProbabilityOfPrecipitation ?? 0,
                    Condition = p.ShortForecast,
                })
                .ToList(),
            IsTomorrow = window.IsTomorrow,
            Alerts = MapAlerts(alerts, now),
        };
    }

    /// <summary>The hourly period covering "now": the LATEST period that has
    /// started (or starts within the grace window) — for an ascending feed
    /// that is the one whose [start, end) spans now. When no period qualifies
    /// — the late-night tomorrow case, where the day's first period lies more
    /// than the grace window ahead — the first period is shown regardless,
    /// because "no conditions yet" is not a state the UI models.</summary>
    private static NwsForecastPeriod SelectCurrentPeriod(
        IReadOnlyList<NwsForecastPeriod> periods, DateTime now)
    {
        var horizon = new DateTimeOffset(now, TimeSpan.Zero).Add(CurrentPeriodGrace);
        return periods.LastOrDefault(p => p.StartTime <= horizon) ?? periods[0];
    }

    /// <summary>First 12h period overlapping the displayed local day whose
    /// detailedForecast carries prose — NWS leaves some periods' prose empty,
    /// so the scan continues to the next overlapping period. Overlap is
    /// half-open against the period's own-offset wall clock: a period belongs
    /// to the day when its start or end lands on it (e.g. "Tonight"
    /// 18:00–06:00 covers both its start day and the following morning).</summary>
    private static string? SelectDetailedForecast(
        IReadOnlyList<NwsForecastPeriod> periods, DateOnly localDate)
    {
        foreach (var period in periods)
        {
            var startsOnOrBefore = DateOnly.FromDateTime(period.StartTime.DateTime) <= localDate;
            var endsOnOrAfter = DateOnly.FromDateTime(period.EndTime.DateTime) >= localDate;
            if (startsOnOrBefore && endsOnOrAfter &&
                !string.IsNullOrWhiteSpace(period.DetailedForecast))
            {
                return period.DetailedForecast;
            }
        }

        return null;
    }

    /// <summary>Alerts for the banners: expired ones dropped (<c>expires</c>
    /// before now — a null expiry never expires), then deduplicated by event
    /// key keeping the first occurrence, in feed order.</summary>
    private static List<WeatherAlert> MapAlerts(IReadOnlyList<NwsAlert> alerts, DateTime now)
    {
        var nowInstant = new DateTimeOffset(now, TimeSpan.Zero);
        var seenEvents = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<WeatherAlert>();

        foreach (var alert in alerts)
        {
            if (alert.Expires is not null && alert.Expires.Value < nowInstant)
            {
                continue;
            }

            var title = alert.Event ?? alert.Headline ?? string.Empty;
            if (!seenEvents.Add(title))
            {
                continue;
            }

            result.Add(new WeatherAlert
            {
                Severity = alert.Severity ?? string.Empty,
                Title = title,
                Description = alert.Description ?? string.Empty,
            });
        }

        return result;
    }

    /// <summary>"City, ST" from the point's relativeLocation, tolerating a
    /// missing half; falls back to <see cref="FallbackLocationLabel"/> when
    /// NWS resolved no place at all.</summary>
    private static string FormatLocationLabel(NwsPoints points)
    {
        var city = string.IsNullOrWhiteSpace(points.City) ? null : points.City.Trim();
        var state = string.IsNullOrWhiteSpace(points.State) ? null : points.State.Trim();

        return (city, state) switch
        {
            (not null, not null) => $"{city}, {state}",
            (not null, null) => city,
            (null, not null) => state,
            _ => FallbackLocationLabel,
        };
    }

    /// <summary>Four-decimal coordinate in invariant culture with a dot
    /// decimal, trailing zeros trimmed — the precision the points endpoint
    /// documents, independent of the host's locale.</summary>
    internal static string FormatCoordinate(double value) =>
        Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private Uri BuildUri(string pathOrUrl) => new(new Uri(_options.BaseUrl), pathOrUrl);

    private async Task<string> SendAsync(Uri url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        // NWS policy: identify on EVERY request — stamped here rather than on
        // handler defaults so a shared HttpClient cannot lose it. An unset
        // value is a configuration error and fails loudly at first use: a
        // silent skip would send unidentified traffic until NWS starts
        // rejecting it.
        if (string.IsNullOrWhiteSpace(_options.NwsUserAgent))
        {
            throw new InvalidOperationException(
                $"Weather:{nameof(WeatherOptions.NwsUserAgent)} is not configured — the NWS API requires an identifying User-Agent.");
        }

        request.Headers.UserAgent.ParseAdd(_options.NwsUserAgent);

        // Per-request budget from options; links the caller's cancellation so
        // an aborted request stops immediately. The budget covers the whole
        // call including the Polly retry — Task 9's wiring owns the tradeoff.
        using var timeoutCts = _options.TimeoutSeconds > 0
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        timeoutCts?.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        var effectiveToken = timeoutCts?.Token ?? cancellationToken;

        using var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, effectiveToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(effectiveToken);
    }

    /// <summary>Write-side normalization of incoming instants, mirroring
    /// <c>PortalDbContext.NormalizeOnWrite</c>: Kind=Local converts,
    /// Kind=Unspecified is assumed UTC (portal code never produces local
    /// instants), Kind=Utc passes through. Keeps DateTimeOffset math from
    /// silently applying the machine's zone to an unmarked value.</summary>
    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        _ => value,
    };

    private async Task<NwsForecast> FetchForecastAsync(string url, CancellationToken cancellationToken)
    {
        var json = await SendAsync(BuildUri(url), cancellationToken);
        return ParseForecast(json);
    }

    // -- JSON parsing ------------------------------------------------------

    internal static NwsPoints ParsePoints(string json)
    {
        var dto = JsonSerializer.Deserialize<NwsPointsDto>(json, Json)
            ?? throw new InvalidOperationException("NWS points response was empty.");

        var properties = dto.Properties
            ?? throw new InvalidOperationException("NWS points response is missing 'properties'.");

        // The two feed URLs are the whole point of the call; a response
        // without them is a contract violation the caller cannot recover from.
        var forecast = properties.Forecast
            ?? throw new InvalidOperationException("NWS points response is missing 'forecast'.");
        var forecastHourly = properties.ForecastHourly
            ?? throw new InvalidOperationException("NWS points response is missing 'forecastHourly'.");

        // relativeLocation is optional: outside the U.S. NWS answers 404, but
        // even inside it the place label may be absent — the report maps that
        // to its fallback label instead of failing.
        var relative = properties.RelativeLocation?.Properties;

        return new NwsPoints
        {
            ForecastUrl = forecast,
            ForecastHourlyUrl = forecastHourly,
            City = relative?.City,
            State = relative?.State,
        };
    }

    internal static NwsForecast ParseForecast(string json)
    {
        var dto = JsonSerializer.Deserialize<NwsForecastDto>(json, Json)
            ?? throw new InvalidOperationException("NWS forecast response was empty.");

        var periods = (dto.Properties?.Periods ?? Enumerable.Empty<NwsPeriodDto>())
            .Select(ToPeriod)
            .ToList();

        return new NwsForecast { Periods = periods };
    }

    internal static IReadOnlyList<NwsAlert> ParseAlerts(string json)
    {
        var dto = JsonSerializer.Deserialize<NwsAlertsDto>(json, Json)
            ?? throw new InvalidOperationException("NWS alerts response was empty.");

        return (dto.Features ?? Enumerable.Empty<NwsAlertFeatureDto>())
            .Select(feature => feature.Properties)
            .OfType<NwsAlertPropertiesDto>()
            .Select(properties => new NwsAlert
            {
                Event = properties.Event,
                Severity = properties.Severity,
                Headline = properties.Headline,
                Description = properties.Description,
                Expires = ParseOptionalInstant(properties.Expires),
            })
            .ToList();
    }

    private static NwsForecastPeriod ToPeriod(NwsPeriodDto dto)
    {
        // Loud contract violations: a missing temperature (silently 0°F) or a
        // non-Fahrenheit unit (silently reported as °F) would corrupt the
        // report's high/low and hero block — surfaced, not swallowed.
        var temperatureF = dto.Temperature
            ?? throw new InvalidOperationException("NWS forecast period is missing 'temperature'.");
        TemperatureUnitCheck(dto.TemperatureUnit);

        return new NwsForecastPeriod
        {
            Number = dto.Number,
            Name = dto.Name ?? string.Empty,
            StartTime = ParseInstant(dto.StartTime, "startTime"),
            EndTime = ParseInstant(dto.EndTime, "endTime"),
            IsDaytime = dto.IsDaytime,
            TemperatureF = temperatureF,
            ProbabilityOfPrecipitation = dto.ProbabilityOfPrecipitation?.Value,
            ShortForecast = dto.ShortForecast,
            DetailedForecast = dto.DetailedForecast,
            Icon = dto.Icon,
        };
    }

    /// <summary>Validates the period's temperature unit; the report models
    /// temperatures in °F only, and NWS's default unit is "F".</summary>
    private static void TemperatureUnitCheck(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit) ||
            !string.Equals(unit.Trim(), "F", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"NWS forecast period uses temperature unit '{unit ?? "null"}' — this client models °F only.");
        }
    }

    /// <summary>Parses an NWS ISO 8601 instant carrying its UTC offset. The
    /// offset is load-bearing (the today-window selector reads it per period),
    /// so a string without one is a contract violation rather than silently
    /// reinterpreted by the machine's zone; AssumeUniversal covers the
    /// offset-less form by anchoring it to UTC.</summary>
    private static DateTimeOffset ParseInstant(string? iso, string field)
    {
        if (string.IsNullOrWhiteSpace(iso))
        {
            throw new InvalidOperationException($"NWS forecast period is missing '{field}'.");
        }

        return DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }

    private static DateTimeOffset? ParseOptionalInstant(string? iso) =>
        string.IsNullOrWhiteSpace(iso)
            ? null
            : DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}

/// <summary>
/// Polly resilience for the NWS HttpClient (design.md §9: one retry, then
/// circuit breaker). Transient = network errors, 408 and 5xx — the
/// <c>HandleTransientHttpError</c> predicate. Retry delay is zero: NWS
/// failures are not millisecond blips, an immediate second attempt keeps the
/// endpoint responsive, and Task 9's cache layer backstops sustained outages.
/// Attach once when registering the named client, e.g.
/// <c>services.AddHttpClient(NwsClient.HttpClientName).AddResilience();</c>
/// </summary>
public static class NwsResilience
{
    /// <summary>Transient failures are retried once per request.</summary>
    public const int MaxRetries = 1;

    /// <summary>Immediate retry — keeps test runs fast by construction.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.Zero;

    /// <summary>Consecutive failed REQUESTS (retries are masked inside) before the circuit opens.</summary>
    public const int CircuitBreakerThreshold = 3;

    /// <summary>How long the circuit stays open before half-opening. Chosen
    /// comfortably longer than a test run so breaker behavior is deterministic.</summary>
    public static readonly TimeSpan CircuitBreakerDuration = TimeSpan.FromSeconds(30);

    public static IHttpClientBuilder AddResilience(this IHttpClientBuilder builder) => builder
        // Breaker outermost: it counts each completed request, so a request's
        // internal retry does not double-count toward the threshold.
        .AddTransientHttpErrorPolicy(policy => policy.CircuitBreakerAsync(
            handledEventsAllowedBeforeBreaking: CircuitBreakerThreshold,
            durationOfBreak: CircuitBreakerDuration))
        // WaitAndRetryAsync (not RetryAsync): Polly 7's result-based
        // RetryAsync overloads carry no explicit sleep provider (they retry
        // immediately by default). Stating the zero delay here keeps the
        // policy self-documenting instead of implied by an omitted provider.
        .AddTransientHttpErrorPolicy(policy => policy.WaitAndRetryAsync(
            retryCount: MaxRetries,
            sleepDurationProvider: _ => RetryDelay));
}
