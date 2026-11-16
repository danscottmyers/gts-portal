using FluentAssertions;
using Portal.Modules.Weather.TodayReport;

namespace Portal.Modules.Weather.Tests.TodayReport;

/// <summary>
/// Pins the DST-safe "today" rule (design.md §7): the location's local
/// calendar day is derived from the UTC offset embedded in the NWS forecast
/// periods — never the server's clock zone and never a timezone database.
/// Every test injects a fixed <see cref="FakeClock"/> instant, so results are
/// deterministic no matter where or when they run.
/// </summary>
public class TodayWindowSelectorTests
{
    private readonly TodayWindowSelector _selector = new();

    [Fact]
    public void Today_periods_returned_when_present()
    {
        // Arrange — a normal mid-afternoon fetch: 13:45 CST (−06:00). The feed
        // spans today's remaining hours plus the start of tomorrow.
        var periods = new[]
        {
            TestPeriods.Hour("2026-11-16T13:00:00-06:00", tempF: 57),
            TestPeriods.Hour("2026-11-16T14:00:00-06:00", tempF: 61),
            TestPeriods.Hour("2026-11-16T23:00:00-06:00", tempF: 55),
            TestPeriods.Hour("2026-11-17T00:00:00-06:00", tempF: 45),
        };
        var now = FakeClock.At("2026-11-16T19:45:00Z"); // 13:45 CST

        // Act
        var window = _selector.Select(periods, now.UtcNow);

        // Assert — today's periods only, in feed order; the midnight period
        // belongs to tomorrow and stays out.
        window.IsTomorrow.Should().BeFalse();
        window.LocalDate.Should().Be(new DateOnly(2026, 11, 16));
        window.Periods.Select(p => p.StartTime)
            .Should().Equal(
                periods[0].StartTime, periods[1].StartTime, periods[2].StartTime);
        window.Periods.Should().NotContain(periods[3]);
    }

    [Fact]
    public void Late_night_returns_tomorrow_flagged_isTomorrow()
    {
        // Arrange — 23:58 local: the feed has already rolled over, its first
        // hourly period starts at 00:00 of the NEXT local day, so "today"
        // holds no periods at all.
        var periods = new[]
        {
            TestPeriods.Hour("2026-11-17T00:00:00-06:00", tempF: 45),
            TestPeriods.Hour("2026-11-17T01:00:00-06:00", tempF: 42),
            TestPeriods.Hour("2026-11-17T02:00:00-06:00", tempF: 40),
        };
        var now = FakeClock.At("2026-11-17T05:58:00Z"); // 23:58 Nov 16 CST

        // Act
        var window = _selector.Select(periods, now.UtcNow);

        // Assert — instead of an empty window, the next local day is shown
        // (design.md §9 edge case), flagged so the UI can label it.
        window.IsTomorrow.Should().BeTrue();
        window.LocalDate.Should().Be(new DateOnly(2026, 11, 17));
        window.Periods.Select(p => p.Number).Should().Equal(
            periods[0].Number, periods[1].Number, periods[2].Number);
    }

    [Fact]
    public void DST_boundary_periods_are_dated_with_their_own_offsets()
    {
        // Arrange — spring forward, 2026-03-08 (CST −05:00 → CDT −04:00 at
        // 02:00 local, which never exists). Now is 00:30 local (−05:00). The
        // feed carries −05:00 periods for the early hours, a skipped 02:00,
        // −04:00 periods from 03:00 on, evening of the same local day, and a
        // period starting 00:00 of the NEXT local day.
        //
        // The trap: applying the FIRST period's offset to every period would
        // date the last one (00:00 −04:00 = 04:00Z) as "2026-03-08 23:00" and
        // wrongly pull it into today. Rule 5 — per-period own-offset — is what
        // keeps each period on its correct local date.
        var periods = new[]
        {
            TestPeriods.Hour("2026-03-08T00:00:00-05:00", tempF: 40),
            TestPeriods.Hour("2026-03-08T01:00:00-05:00", tempF: 39),
            TestPeriods.Hour("2026-03-08T03:00:00-04:00", tempF: 45), // post-jump offset
            TestPeriods.Hour("2026-03-08T20:00:00-04:00", tempF: 52), // 00:00Z next day, still Mar 8
            TestPeriods.Hour("2026-03-09T00:00:00-04:00", tempF: 47), // next local day
        };
        var now = FakeClock.At("2026-03-08T06:30:00Z"); // 00:30 CST

        // Act
        var window = _selector.Select(periods, now.UtcNow);

        // Assert — both offsets are present in the selected window, the
        // skipped 02:00 hour leaves no gap artifact, and the Mar 9 period is
        // excluded despite sitting only one instant-hour past the boundary.
        window.IsTomorrow.Should().BeFalse();
        window.LocalDate.Should().Be(new DateOnly(2026, 3, 8));
        window.Periods.Should().Equal(periods[0], periods[1], periods[2], periods[3]);
        window.Periods.Should().NotContain(periods[4]);

        // The post-jump period really is on Mar 8 by its own offset.
        periods[2].StartTime.Should().Be(new DateTimeOffset(2026, 3, 8, 3, 0, 0, TimeSpan.FromHours(-4)));
        DateOnly.FromDateTime(periods[2].StartTime.DateTime).Should().Be(new DateOnly(2026, 3, 8));
    }

    [Fact]
    public void Fall_back_repeated_hour_periods_both_land_in_the_window()
    {
        // Arrange — fall back, 2026-11-01 (CDT −05:00 → CST −06:00 at 02:00):
        // 01:00 local occurs TWICE. The feed carries both occurrences as
        // separate periods — same wall clock, different offsets, different
        // instants (06:00Z and 07:00Z).
        var periods = new[]
        {
            TestPeriods.Hour("2026-11-01T00:00:00-05:00", tempF: 50),
            TestPeriods.Hour("2026-11-01T01:00:00-05:00", tempF: 48),
            TestPeriods.Hour("2026-11-01T01:00:00-06:00", tempF: 47),
            TestPeriods.Hour("2026-11-01T02:00:00-06:00", tempF: 46),
        };
        var now = FakeClock.At("2026-11-01T06:30:00Z"); // 01:30, second occurrence (−06:00)

        // Act
        var window = _selector.Select(periods, now.UtcNow);

        // Assert — rule 1 takes the FIRST period's offset (−05:00), so
        // 06:30Z dates as 01:30 Nov 1: today is Nov 1. Every period is dated
        // Nov 1 by its OWN offset, so both occurrences of the repeated hour
        // land in the window — neither is dropped nor double-shifted.
        window.IsTomorrow.Should().BeFalse();
        window.LocalDate.Should().Be(new DateOnly(2026, 11, 1));
        window.Periods.Should().Equal(periods);

        var repeatedHour = window.Periods
            .Where(p => p.StartTime.DateTime.Hour == 1)
            .ToList();
        repeatedHour.Should().HaveCount(2);
        repeatedHour[0].StartTime.Offset.Should().Be(TimeSpan.FromHours(-5));
        repeatedHour[1].StartTime.Offset.Should().Be(TimeSpan.FromHours(-6));
        repeatedHour[1].StartTime.UtcDateTime.Should().Be(new DateTime(2026, 11, 1, 7, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void TodayLocal_comes_from_the_first_periods_offset_not_the_UTC_date()
    {
        // Arrange — 05:00Z on Nov 17 UTC is 23:00 on Nov 16 in −06:00: the
        // location's local day differs from the server's UTC date. The feed
        // starts with the current hour.
        var periods = new[]
        {
            TestPeriods.Hour("2026-11-16T23:00:00-06:00", tempF: 55),
            TestPeriods.Hour("2026-11-17T00:00:00-06:00", tempF: 45),
        };
        var now = FakeClock.At("2026-11-17T05:00:00Z"); // UTC date is Nov 17

        // Act
        var window = _selector.Select(periods, now.UtcNow);

        // Assert — "today" is Nov 16 at the location: the 23:00 period is in,
        // the 00:00 period is tomorrow's.
        window.LocalDate.Should().Be(new DateOnly(2026, 11, 16));
        window.IsTomorrow.Should().BeFalse();
        window.Periods.Should().Equal(periods[0]);
    }

    [Fact]
    public void Empty_feed_yields_an_empty_window_without_throwing()
    {
        // Arrange — no periods at all: no offset to derive a date from.
        var now = FakeClock.At("2026-11-16T19:45:00Z");

        // Act
        var window = _selector.Select([], now.UtcNow);

        // Assert — an empty, non-tomorrow window; the report mapping turns
        // this into "no hourly data" rather than a crash.
        window.Periods.Should().BeEmpty();
        window.IsTomorrow.Should().BeFalse();
        window.LocalDate.Should().Be(default);
    }
}
