namespace Portal.Modules.Weather.TodayReport;

/// <summary>
/// The DST-safe "today" window over NWS forecast periods (design.md §7:
/// "the location's local calendar day, derived from the UTC offset embedded
/// in NWS forecast periods — no extra timezone API").
///
/// Rules, in order:
/// 1. The location's offset is the FIRST period's <c>startTime</c> offset.
/// 2. <c>todayLocal = (now + offset).Date</c>.
/// 3. Today's periods are those whose <c>startTime</c>, interpreted with ITS
///    OWN offset, falls on <c>todayLocal</c>.
/// 4. If no period lands on today (late-night fetch before the feed rolls
///    over), the next local day's periods are selected and flagged
///    <c>IsTomorrow</c> instead of returning an empty window.
/// 5. Every period is dated with its own offset — near a spring-forward the
///    feed carries −05:00 and −04:00 periods side by side, and only a
///    per-period comparison keeps each period on its correct local date.
///
/// Pure function: the caller supplies "now" (from <c>IClock</c>), so results
/// are deterministic under test. Period order is preserved as NWS emits it.
/// </summary>
public sealed class TodayWindowSelector
{
    /// <summary>Selects the window of periods for the displayed local day.</summary>
    /// <param name="periods">NWS hourly periods in feed order (may be empty).</param>
    /// <param name="utcNow">The current instant (UTC, e.g. <c>IClock.UtcNow</c>).</param>
    public TodayWindow Select(IReadOnlyList<Nws.NwsForecastPeriod> periods, DateTime utcNow)
    {
        if (periods.Count == 0)
        {
            // No feed data — nothing to select and no offset to derive a date
            // from. Callers (the report mapping) treat this as "no hourly data".
            return new TodayWindow(periods, IsTomorrow: false, LocalDate: default);
        }

        // Contract alignment, mirroring PortalDbContext.NormalizeOnWrite:
        // Kind=Local converts to UTC, Kind=Unspecified is assumed UTC and
        // marked, Kind=Utc passes through. Defensive here because this is a
        // public pure function — a mis-kinded instant would otherwise date
        // "today" at the wrong wall clock without any signal.
        var now = utcNow.Kind switch
        {
            DateTimeKind.Local => utcNow.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(utcNow, DateTimeKind.Utc),
            _ => utcNow,
        };

        // Rule 1: the location's offset comes from the first period. All
        // periods for the current hour carry the offset in force there, so a
        // feed fetched anywhere on Earth dates "today" at the LOCATION, not
        // at the server.
        var locationOffset = periods[0].StartTime.Offset;

        // Rule 2: shift the instant by the location's offset to get the
        // location's wall clock, then take its calendar date.
        var todayLocal = LocalDateOf(now + locationOffset);

        // Rules 3 & 5: per-period own-offset comparison.
        var todays = FilterByLocalDate(periods, todayLocal);
        if (todays.Count > 0)
        {
            return new TodayWindow(todays, IsTomorrow: false, todayLocal);
        }

        // Rule 4: late-night fetch — the feed already rolled over to the next
        // local day, so "today" has no periods. Show tomorrow's day instead
        // of an empty section (design.md §9 edge case).
        var tomorrowLocal = todayLocal.AddDays(1);
        var tomorrows = FilterByLocalDate(periods, tomorrowLocal);
        return new TodayWindow(tomorrows, IsTomorrow: true, tomorrowLocal);
    }

    /// <summary>Periods whose startTime — read in the period's OWN offset —
    /// falls on <paramref name="localDate"/>, in feed order.</summary>
    private static List<Nws.NwsForecastPeriod> FilterByLocalDate(
        IReadOnlyList<Nws.NwsForecastPeriod> periods,
        DateOnly localDate)
    {
        var matched = new List<Nws.NwsForecastPeriod>();
        foreach (var period in periods)
        {
            // DateTimeOffset.DateTime keeps the wall clock in the period's
            // stored offset; its Date is that offset's calendar date. This is
            // the rule-5 point: no shared offset is imposed on any period.
            if (DateOnly.FromDateTime(period.StartTime.DateTime) == localDate)
            {
                matched.Add(period);
            }
        }

        return matched;
    }

    /// <summary>Calendar date of a wall-clock value (instant already shifted).</summary>
    private static DateOnly LocalDateOf(DateTime wallClock) => DateOnly.FromDateTime(wallClock.Date);
}

/// <summary>
/// Result of <see cref="TodayWindowSelector.Select"/>: the periods belonging
/// to the displayed local day, whether that day is actually tomorrow, and the
/// local calendar date the window represents.
/// </summary>
/// <param name="Periods">Selected periods in feed order. Empty only when the
/// feed itself was empty.</param>
/// <param name="IsTomorrow">True when no period landed on today's local date
/// (late-night fetch) and tomorrow's day is displayed instead.</param>
/// <param name="LocalDate">The local calendar day the window represents —
/// today's date, or tomorrow's when <paramref name="IsTomorrow"/>. Drives the
/// 12h-period overlap check in the report mapping.</param>
public sealed record TodayWindow(
    IReadOnlyList<Nws.NwsForecastPeriod> Periods,
    bool IsTomorrow,
    DateOnly LocalDate);
