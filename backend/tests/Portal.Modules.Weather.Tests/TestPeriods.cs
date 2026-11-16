using Portal.Modules.Weather.Nws;

namespace Portal.Modules.Weather.Tests;

/// <summary>
/// Builder for ad-hoc forecast periods used where a scenario cannot come from
/// the shared fixtures (the DST boundary case, the late-night tomorrow case).
/// Times are passed as ISO 8601 strings WITH their offsets so each test states
/// exactly which offset every period carries. No mutable state: tests that
/// care about <c>Number</c> pass it explicitly; the rest get a constant.
/// </summary>
internal static class TestPeriods
{
    /// <summary>One hourly period; <paramref name="endTime"/> defaults to one
    /// hour after <paramref name="startTime"/>.</summary>
    public static NwsForecastPeriod Hour(
        string startTime,
        int tempF,
        int? precipChancePct = null,
        string? shortForecast = "Clear",
        string? endTime = null,
        string name = "Hour",
        int number = 1)
    {
        var start = DateTimeOffset.Parse(startTime);
        return new NwsForecastPeriod
        {
            Number = number,
            Name = name,
            StartTime = start,
            EndTime = endTime is null ? start.AddHours(1) : DateTimeOffset.Parse(endTime),
            IsDaytime = true,
            TemperatureF = tempF,
            ProbabilityOfPrecipitation = precipChancePct,
            ShortForecast = shortForecast,
            DetailedForecast = string.Empty,
            Icon = null,
        };
    }
}
