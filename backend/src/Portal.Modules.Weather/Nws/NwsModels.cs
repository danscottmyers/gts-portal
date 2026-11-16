using System.Text.Json.Serialization;

namespace Portal.Modules.Weather.Nws;

// ---------------------------------------------------------------------------
// Wire DTOs — the api.weather.gov JSON shapes this client consumes. Only the
// members the weather sub-app needs are modeled; unknown members are ignored
// by System.Text.Json so upstream additions never break parsing.
// ---------------------------------------------------------------------------

/// <summary>Wire shape of <c>GET /points/{lat},{lon}</c> (real NWS GeoJSON).</summary>
public sealed class NwsPointsDto
{
    [JsonPropertyName("properties")]
    public NwsPointsPropertiesDto? Properties { get; init; }
}

/// <summary>Gridpoint forecast URLs plus the reverse-geocoded place label.</summary>
public sealed class NwsPointsPropertiesDto
{
    [JsonPropertyName("forecast")]
    public string? Forecast { get; init; }

    [JsonPropertyName("forecastHourly")]
    public string? ForecastHourly { get; init; }

    [JsonPropertyName("relativeLocation")]
    public NwsRelativeLocationDto? RelativeLocation { get; init; }
}

/// <summary>GeoJSON feature wrapper — the place details live under <c>properties</c>.</summary>
public sealed class NwsRelativeLocationDto
{
    [JsonPropertyName("properties")]
    public NwsRelativeLocationPropertiesDto? Properties { get; init; }
}

/// <summary>City/state of the resolved point; absent outside the U.S.</summary>
public sealed class NwsRelativeLocationPropertiesDto
{
    [JsonPropertyName("city")]
    public string? City { get; init; }

    [JsonPropertyName("state")]
    public string? State { get; init; }
}

/// <summary>Wire shape of the forecast endpoints (<c>…/forecast</c> and <c>…/forecast/hourly</c>).</summary>
public sealed class NwsForecastDto
{
    [JsonPropertyName("properties")]
    public NwsForecastPropertiesDto? Properties { get; init; }
}

/// <summary>Both feeds carry <c>periods[]</c>; hourly are 1h periods, the 12h feed's span half-days.</summary>
public sealed class NwsForecastPropertiesDto
{
    [JsonPropertyName("periods")]
    public List<NwsPeriodDto>? Periods { get; init; }
}

/// <summary>One forecast period as NWS emits it. <c>startTime</c>/<c>endTime</c> are ISO 8601
/// with the location's UTC offset embedded (e.g. <c>2026-11-16T13:00:00-06:00</c>) — that
/// offset is what makes the "today" window DST-safe without a timezone database.</summary>
public sealed class NwsPeriodDto
{
    [JsonPropertyName("number")]
    public int Number { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("startTime")]
    public string? StartTime { get; init; }

    [JsonPropertyName("endTime")]
    public string? EndTime { get; init; }

    [JsonPropertyName("isDaytime")]
    public bool IsDaytime { get; init; }

    /// <summary>Nullable at the wire: a period without a temperature is a
    /// contract violation the parser rejects loudly (a silently-0°F value
    /// could otherwise win the high/low aggregation and reach the hero block).</summary>
    [JsonPropertyName("temperature")]
    public int? Temperature { get; init; }

    [JsonPropertyName("temperatureUnit")]
    public string? TemperatureUnit { get; init; }

    /// <summary>Nested in NWS JSON as <c>{ "value": 20|null }</c>; null means "no estimate".</summary>
    [JsonPropertyName("probabilityOfPrecipitation")]
    public NwsProbabilityDto? ProbabilityOfPrecipitation { get; init; }

    [JsonPropertyName("shortForecast")]
    public string? ShortForecast { get; init; }

    [JsonPropertyName("detailedForecast")]
    public string? DetailedForecast { get; init; }

    [JsonPropertyName("icon")]
    public string? Icon { get; init; }
}

/// <summary>Nullable container NWS uses for numeric estimates (<c>probabilityOfPrecipitation.value</c>).</summary>
public sealed class NwsProbabilityDto
{
    [JsonPropertyName("value")]
    public int? Value { get; init; }
}

/// <summary>Wire shape of <c>GET /alerts/active?point=…</c>.</summary>
public sealed class NwsAlertsDto
{
    [JsonPropertyName("features")]
    public List<NwsAlertFeatureDto>? Features { get; init; }
}

/// <summary>GeoJSON feature wrapper for one alert.</summary>
public sealed class NwsAlertFeatureDto
{
    [JsonPropertyName("properties")]
    public NwsAlertPropertiesDto? Properties { get; init; }
}

/// <summary>The alert fields the report surfaces. <c>expires</c> is ISO 8601 UTC
/// (<c>Z</c>) and may be null for products without a set expiry.</summary>
public sealed class NwsAlertPropertiesDto
{
    [JsonPropertyName("event")]
    public string? Event { get; init; }

    [JsonPropertyName("severity")]
    public string? Severity { get; init; }

    [JsonPropertyName("headline")]
    public string? Headline { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("expires")]
    public string? Expires { get; init; }
}

// ---------------------------------------------------------------------------
// Parsed models — what the rest of the module works with. Dates become
// DateTimeOffset (offset preserved, per-period offsets stay intact) and
// nested PoP is flattened.
// ---------------------------------------------------------------------------

/// <summary>Result of <see cref="NwsClient.GetPointAsync"/>: the two forecast feed
/// URLs and the place label, when NWS resolved one.</summary>
public sealed class NwsPoints
{
    /// <summary>12h forecast feed URL for the gridpoint.</summary>
    public required string ForecastUrl { get; init; }

    /// <summary>Hourly forecast feed URL for the gridpoint.</summary>
    public required string ForecastHourlyUrl { get; init; }

    /// <summary>City from <c>relativeLocation</c>; null when NWS did not resolve it.</summary>
    public string? City { get; init; }

    /// <summary>State from <c>relativeLocation</c>; null when NWS did not resolve it.</summary>
    public string? State { get; init; }
}

/// <summary>One parsed forecast period (hourly or 12h). Kept offset-aware on
/// purpose: the today-window selector compares each period against "today"
/// using the period's OWN offset, which is what keeps a DST boundary from
/// shifting periods between local days.</summary>
public sealed class NwsForecastPeriod
{
    public required int Number { get; init; }

    /// <summary>NWS display name, e.g. "This Afternoon", "Tonight".</summary>
    public required string Name { get; init; }

    /// <summary>Period start as emitted, preserving the location offset in force.</summary>
    public required DateTimeOffset StartTime { get; init; }

    /// <summary>Period end as emitted, preserving the location offset in force.</summary>
    public required DateTimeOffset EndTime { get; init; }

    /// <summary>Daylight flag from NWS. Unused by this iteration's report (the
    /// frontend infers day/night from the icon) — modeled so later tasks need
    /// no reparse.</summary>
    public bool IsDaytime { get; init; }

    /// <summary>Temperature in °F (NWS returns integers in its default unit).</summary>
    public required int TemperatureF { get; init; }

    /// <summary>Precipitation probability 0–100; null when NWS provides none
    /// (treated as 0 by the report aggregation).</summary>
    public int? ProbabilityOfPrecipitation { get; init; }

    public required string? ShortForecast { get; init; }

    public required string? DetailedForecast { get; init; }

    /// <summary>NWS icon URL for the period's condition.</summary>
    public required string? Icon { get; init; }
}

/// <summary>A parsed forecast feed (hourly or 12h).</summary>
public sealed class NwsForecast
{
    public required IReadOnlyList<NwsForecastPeriod> Periods { get; init; }
}

/// <summary>One parsed active alert.</summary>
public sealed class NwsAlert
{
    public required string? Severity { get; init; }

    /// <summary>NWS event key (e.g. "Severe Thunderstorm Warning") — the
    /// deduplication key for the report.</summary>
    public required string? Event { get; init; }

    public required string? Headline { get; init; }

    public required string? Description { get; init; }

    /// <summary>Expiry instant; null means no expiry was set (never filtered as expired).</summary>
    public required DateTimeOffset? Expires { get; init; }
}
