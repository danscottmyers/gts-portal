using FluentAssertions;
using Microsoft.Extensions.Options;
using Portal.Modules.Weather.Nws;
using Portal.Modules.Weather.Time;
using Portal.Modules.Weather.TodayReport;

namespace Portal.Modules.Weather.Tests.Nws;

/// <summary>
/// Pins the NWS → <see cref="TodayWeatherReport"/> mapping (design.md §7
/// shape) against the recorded fixture JSONs — exact values, feed order,
/// the high/low and max-PoP aggregations, current-period selection, alert
/// dedup/expiry and the late-night isTomorrow composition. All data comes
/// from embedded fixtures; no network and no Docker.
/// </summary>
public class NwsClientMappingTests
{
    /// <summary>The shared "normal day" scenario: Bentonville, AR, 13:45 CST.</summary>
    private const string NormalNow = "2026-11-16T19:45:00Z";

    [Fact]
    public void Location_label_joins_city_and_state()
    {
        // Arrange + Act
        var report = BuildReportFromFixtures(FakeClock.At(NormalNow));

        // Assert
        report.LocationLabel.Should().Be("Bentonville, AR");
    }

    [Fact]
    public void Location_label_falls_back_when_NWS_resolves_no_place()
    {
        // Arrange — relativeLocation is optional upstream; each absence shape
        // must degrade gracefully instead of producing "null, " labels.
        var client = CreateMappingClient(FakeClock.At(NormalNow));

        // Act + Assert — neither part: the neutral fallback.
        client.BuildTodayReport(Points(city: null, state: null), Forecast([]), Forecast([]), [])
            .LocationLabel.Should().Be(NwsClient.FallbackLocationLabel);

        // City without state: the label keeps what NWS did resolve.
        client.BuildTodayReport(Points(city: "Bentonville", state: null), Forecast([]), Forecast([]), [])
            .LocationLabel.Should().Be("Bentonville");

        // State without city.
        client.BuildTodayReport(Points(city: null, state: "AR"), Forecast([]), Forecast([]), [])
            .LocationLabel.Should().Be("AR");
    }

    [Fact]
    public void Current_conditions_come_from_the_hourly_period_covering_now()
    {
        // Arrange + Act — 13:45 CST; the feed's first period (13:00) is the one
        // covering now, so the hero block shows it.
        var clock = FakeClock.At(NormalNow);
        var report = BuildReportFromFixtures(clock);

        // Assert
        report.ObservedAt.Should().Be(clock.UtcNow);
        report.ObservedAt.Kind.Should().Be(DateTimeKind.Utc);
        report.Current.Should().NotBeNull();
        report.Current!.TempF.Should().Be(57);
        report.Current.Condition.Should().Be("Mostly Sunny");
        report.Current.Icon.Should().Be("https://api.weather.gov/icons/land/day/sct?size=medium");
    }

    [Fact]
    public void Current_period_serves_the_days_first_period_even_when_now_is_slightly_before_its_start()
    {
        // Arrange — 12:56 CST, four minutes before the feed's first period
        // (13:00) starts: the start falls inside the 5-minute grace window,
        // so it counts as started and is the latest such period — the day's
        // first period serves as current (no gap in the hero block).
        var clock = FakeClock.At("2026-11-16T18:56:00Z");

        // Act
        var report = BuildReportFromFixtures(clock);

        // Assert
        report.Current!.TempF.Should().Be(57);
        report.Current.Condition.Should().Be("Mostly Sunny");
    }

    [Fact]
    public void Current_period_is_the_latest_one_started_not_the_feed_first()
    {
        // Arrange — 17:45 CST mid-afternoon: the 13:00–17:00 periods have
        // started, and the 18:00 period is 15 minutes ahead (past the grace
        // window). The period "covering now" is the LATEST one that started,
        // not the feed's first.
        var clock = FakeClock.At("2026-11-16T23:45:00Z");

        // Act
        var report = BuildReportFromFixtures(clock);

        // Assert — the 17:00 period is current. The feed's first period
        // (57°F) would mean the first-match bug is back.
        report.Current!.TempF.Should().Be(62);
        report.Current.Condition.Should().Be("Showers And Thunderstorms Likely");
        report.Today.ShortForecast.Should().Be("Showers And Thunderstorms Likely");
    }

    [Fact]
    public void Current_period_selects_the_upcoming_period_within_the_grace_window()
    {
        // Arrange — 17:57 CST: the 18:00 period has NOT started yet, but it
        // lies inside the 5-minute grace window, so LastOrDefault's horizon
        // includes it and it becomes the current period. This is the grace
        // window's real observable effect: without it the 17:00 period
        // (62°F) would keep the hero block for the last minutes before the
        // hour rolls over.
        var clock = FakeClock.At("2026-11-16T23:57:00Z");

        // Act
        var report = BuildReportFromFixtures(clock);

        // Assert — the 18:00 period (58°F), not the 17:00 one (62°F). The
        // today window itself is unchanged: both periods are today's.
        report.Current!.TempF.Should().Be(58);
        report.Current.Condition.Should().Be("Showers And Thunderstorms Likely");
        report.Hourly.Should().HaveCount(7);
        report.IsTomorrow.Should().BeFalse();
    }

    [Fact]
    public void Today_summary_aggregates_high_low_and_max_precip_chance()
    {
        // Arrange + Act
        var report = BuildReportFromFixtures(FakeClock.At(NormalNow));

        // Assert — across today's seven periods (13:00–19:00): high is the
        // 16:00 period's 64, low the 19:00 period's 54, and the worst-case
        // precipitation chance is the 17:00 period's 70%.
        report.Today.HighF.Should().Be(64);
        report.Today.LowF.Should().Be(54);
        report.Today.PrecipChancePct.Should().Be(70);

        // The one-line headline is the current period's shortForecast.
        report.Today.ShortForecast.Should().Be("Mostly Sunny");
    }

    [Fact]
    public void DetailedForecast_comes_from_the_first_overlapping_12h_period_with_prose()
    {
        // Arrange + Act — the 12h feed's first overlapping period ("Today",
        // 06:00–18:00) carries an EMPTY detailedForecast; NWS does that for
        // some periods, so the scan continues to "Tonight" (18:00–06:00),
        // which overlaps today too and carries prose.
        var report = BuildReportFromFixtures(FakeClock.At(NormalNow));

        // Assert
        report.Today.DetailedForecast.Should().Be(
            "Showers and thunderstorms likely this evening, then gradually ending after midnight. " +
            "Mostly clear skies overnight with a low around 45.");
    }

    [Fact]
    public void Hourly_rows_map_feed_order_and_utc_times()
    {
        // Arrange + Act — today's window holds periods 1–7 (13:00–19:00 CST);
        // the 00:00 Nov 17 period is tomorrow and stays out.
        var report = BuildReportFromFixtures(FakeClock.At(NormalNow));

        // Assert — times are the period start instants in UTC (the UTC
        // discipline: serialized later by the envelope layer, never local).
        report.Hourly.Should().HaveCount(7);

        var first = report.Hourly[0];
        first.Time.Should().Be(new DateTime(2026, 11, 16, 19, 0, 0, DateTimeKind.Utc));
        first.Time.Kind.Should().Be(DateTimeKind.Utc);
        first.TempF.Should().Be(57);
        first.PrecipChancePct.Should().Be(10);
        first.Condition.Should().Be("Mostly Sunny");

        // A null PoP upstream (period 2) surfaces as 0, never as a gap.
        report.Hourly[1].TempF.Should().Be(61);
        report.Hourly[1].PrecipChancePct.Should().Be(0);

        // Last row is the 19:00 CST period (01:00Z Nov 17).
        report.Hourly[6].Time.Should().Be(new DateTime(2026, 11, 17, 1, 0, 0, DateTimeKind.Utc));
        report.Hourly[6].TempF.Should().Be(54);
        report.Hourly[6].PrecipChancePct.Should().Be(50);
        report.Hourly[6].Condition.Should().Be("Chance Showers And Thunderstorms");
    }

    [Fact]
    public void Alerts_dedupe_by_event_and_drop_expired()
    {
        // Arrange + Act — the fixture holds: two "Severe Thunderstorm Warning"
        // features (two zones under one event), an expired "Flood Advisory"
        // (expires 2026-11-15, before now), and a "Special Weather Statement"
        // with a null expiry (must NOT count as expired).
        var report = BuildReportFromFixtures(FakeClock.At(NormalNow));

        // Assert — dedup keeps the first occurrence per event, in feed order.
        report.Alerts.Should().HaveCount(2);

        report.Alerts[0].Severity.Should().Be("Severe");
        report.Alerts[0].Title.Should().Be("Severe Thunderstorm Warning");
        report.Alerts[0].Description.Should().Be(
            "At 1:45 PM CST, a severe thunderstorm capable of producing 60 mph wind gusts " +
            "was located near Centerton, moving northeast at 40 mph.");

        report.Alerts[1].Severity.Should().Be("Moderate");
        report.Alerts[1].Title.Should().Be("Special Weather Statement");
        report.Alerts[1].Description.Should().Contain("Gusty winds");

        report.Alerts.Should().NotContain(a => a.Title == "Flood Advisory");
    }

    [Fact]
    public void Late_night_fetch_shows_tomorrow_flagged_isTomorrow()
    {
        // Arrange — 23:50 CST: no period remains for today, the feed starts at
        // 00:00 tomorrow. The window is tomorrow's periods; the first period
        // lies 10 minutes ahead (past the grace window), so the current
        // period falls back to it as well.
        var hourly = Forecast(new[]
        {
            TestPeriods.Hour("2026-11-17T00:00:00-06:00", tempF: 45, shortForecast: "Mostly Clear"),
            TestPeriods.Hour("2026-11-17T01:00:00-06:00", tempF: 42, precipChancePct: 25, shortForecast: "Clear"),
            TestPeriods.Hour("2026-11-17T02:00:00-06:00", tempF: 40, shortForecast: "Partly Cloudy"),
        });
        var client = CreateMappingClient(FakeClock.At("2026-11-17T05:50:00Z"));
        var points = NwsClient.ParsePoints(NwsFixtures.Load("nws-points.json"));
        var forecast12h = NwsClient.ParseForecast(NwsFixtures.Load("nws-forecast12h.json"));
        var alerts = NwsClient.ParseAlerts(NwsFixtures.Load("nws-alerts.json"));

        // Act
        var report = client.BuildTodayReport(points, hourly, forecast12h, alerts);

        // Assert
        report.IsTomorrow.Should().BeTrue();
        report.Hourly.Should().HaveCount(3);
        report.Hourly[0].Time.Should().Be(new DateTime(2026, 11, 17, 6, 0, 0, DateTimeKind.Utc));
        report.Current!.TempF.Should().Be(45);
        report.Current.Condition.Should().Be("Mostly Clear");
        report.Today.HighF.Should().Be(45);
        report.Today.LowF.Should().Be(40);
        report.Today.PrecipChancePct.Should().Be(25);

        // The 12h "Tonight" period (18:00 Nov 16 → 06:00 Nov 17) still
        // overlaps tomorrow's date, so its prose is the detailed forecast.
        report.Today.DetailedForecast.Should().Contain("Showers and thunderstorms likely");
    }

    [Fact]
    public void Empty_hourly_feed_maps_to_an_empty_report_shape()
    {
        // Arrange — a feed with no periods at all: the report degrades to an
        // explicitly-empty shape instead of throwing or fabricating values.
        var client = CreateMappingClient(FakeClock.At(NormalNow));
        var points = NwsClient.ParsePoints(NwsFixtures.Load("nws-points.json"));

        // Act
        var report = client.BuildTodayReport(points, Forecast([]), Forecast([]), []);

        // Assert — every per-day surface is honestly empty.
        report.LocationLabel.Should().Be("Bentonville, AR");
        report.ObservedAt.Should().Be(FakeClock.At(NormalNow).UtcNow);
        report.Current.Should().BeNull();
        report.Today.HighF.Should().BeNull();
        report.Today.LowF.Should().BeNull();
        report.Today.PrecipChancePct.Should().Be(0);
        report.Today.ShortForecast.Should().BeNull();
        report.Today.DetailedForecast.Should().BeNull();
        report.Hourly.Should().BeEmpty();
        report.IsTomorrow.Should().BeFalse();
        report.Alerts.Should().BeEmpty();
    }

    // -- helpers -----------------------------------------------------------

    private static NwsClient CreateMappingClient(IClock clock)
    {
        var options = Options.Create(new WeatherOptions());
        // The handler is never contacted by mapping — fail loudly if it were.
        return new NwsClient(
            new HttpClient(new NeverCalledHandler()),
            options,
            clock);
    }

    /// <summary>Full report for the shared fixture scenario at the given instant.</summary>
    private static TodayWeatherReport BuildReportFromFixtures(IClock clock)
    {
        var client = CreateMappingClient(clock);
        return client.BuildTodayReport(
            NwsClient.ParsePoints(NwsFixtures.Load("nws-points.json")),
            NwsClient.ParseForecast(NwsFixtures.Load("nws-hourly.json")),
            NwsClient.ParseForecast(NwsFixtures.Load("nws-forecast12h.json")),
            NwsClient.ParseAlerts(NwsFixtures.Load("nws-alerts.json")));
    }

    private static NwsPoints Points(string? city, string? state) => new()
    {
        ForecastUrl = "https://api.weather.gov/gridpoints/TSA/34,84/forecast",
        ForecastHourlyUrl = "https://api.weather.gov/gridpoints/TSA/34,84/forecast/hourly",
        City = city,
        State = state,
    };

    private static NwsForecast Forecast(NwsForecastPeriod[] periods) => new() { Periods = periods };

    private sealed class NeverCalledHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Mapping must never perform HTTP calls.");
    }
}
