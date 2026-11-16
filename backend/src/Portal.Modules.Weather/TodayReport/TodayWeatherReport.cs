namespace Portal.Modules.Weather.TodayReport;

/// <summary>
/// The weather sub-app's report (design.md §7 response shape). All instants
/// are UTC — serialization to the envelope's ISO 8601 form happens at the API
/// layer, not here. Built by <see cref="Nws.NwsClient.BuildTodayReport"/> from
/// the NWS feeds; the "today" window comes from <see cref="TodayWindowSelector"/>.
/// </summary>
public sealed class TodayWeatherReport
{
    /// <summary>Human place label, e.g. "Bentonville, AR", from the NWS point's
    /// relativeLocation; a neutral fallback when NWS resolved no place.</summary>
    public required string LocationLabel { get; init; }

    /// <summary>When the report was assembled (UTC, from <c>IClock</c>).</summary>
    public required DateTime ObservedAt { get; init; }

    /// <summary>Current conditions from the hourly period covering "now";
    /// null only when the feed carried no periods at all.</summary>
    public required CurrentConditions? Current { get; init; }

    /// <summary>The displayed local day's summary (aggregated across that day's periods).</summary>
    public required TodaySummary Today { get; init; }

    /// <summary>Hourly rows for the displayed day, in feed order.</summary>
    public required IReadOnlyList<HourlyPoint> Hourly { get; init; }

    /// <summary>True when no periods remained for today (late-night fetch) and the
    /// next local day's periods are shown instead.</summary>
    public required bool IsTomorrow { get; init; }

    /// <summary>Active alerts, deduplicated by event key, expired ones filtered out.</summary>
    public required IReadOnlyList<WeatherAlert> Alerts { get; init; }
}

/// <summary>Hero block: what it is like right now.</summary>
public sealed class CurrentConditions
{
    public required int TempF { get; init; }

    /// <summary>NWS shortForecast of the current period.</summary>
    public required string? Condition { get; init; }

    /// <summary>NWS icon URL for the current period.</summary>
    public required string? Icon { get; init; }
}

/// <summary>High/low/precip row for the displayed day. High and low are null only
/// when the day has no forecast periods at all.</summary>
public sealed class TodaySummary
{
    public required int? HighF { get; init; }

    public required int? LowF { get; init; }

    /// <summary>Worst-case precipitation chance (max PoP across the day's periods; 0 when none).</summary>
    public required int PrecipChancePct { get; init; }

    /// <summary>Current period's shortForecast — the one-line headline the UI leads with.</summary>
    public required string? ShortForecast { get; init; }

    /// <summary>First 12h period overlapping the day that carries prose.</summary>
    public required string? DetailedForecast { get; init; }
}

/// <summary>One hourly strip row; <c>time</c> is UTC.</summary>
public sealed class HourlyPoint
{
    public required DateTime Time { get; init; }

    public required int TempF { get; init; }

    /// <summary>0–100; NWS nulls are surfaced as 0.</summary>
    public required int PrecipChancePct { get; init; }

    public required string? Condition { get; init; }
}

/// <summary>One alert banner.</summary>
public sealed class WeatherAlert
{
    /// <summary>NWS severity word, e.g. "Severe", "Moderate", "Minor".</summary>
    public required string Severity { get; init; }

    /// <summary>The NWS event name (falls back to the headline when absent) —
    /// also the deduplication key.</summary>
    public required string Title { get; init; }

    public required string Description { get; init; }
}
