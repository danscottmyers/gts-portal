using System.Text.Json;
using FluentAssertions;
using Portal.Modules.Weather.Nws;

namespace Portal.Modules.Weather.Tests.Nws;

/// <summary>
/// Contract-violation posture of the NWS response parsing. Task 9's upstream
/// failure handling keys on the surfaced exception types, so each shape
/// pins exactly what escapes: structural contract violations (missing
/// required members, unusable values) throw
/// <see cref="InvalidOperationException"/> with a named field, while
/// unparseable JSON throws System.Text.Json's <see cref="JsonException"/>.
/// </summary>
public class NwsClientParsingTests
{
    [Fact]
    public void Period_missing_temperature_throws_instead_of_silently_reporting_0f()
    {
        // Arrange — a 0°F default would win the high/low aggregation and
        // reach the hero block; the missing member must surface instead.
        var json = ForecastJson("""
            {
              "number": 1,
              "name": "This Hour",
              "startTime": "2026-11-16T13:00:00-06:00",
              "endTime": "2026-11-16T14:00:00-06:00",
              "isDaytime": true,
              "temperatureUnit": "F",
              "shortForecast": "Sunny"
            }
            """);

        // Act + Assert
        FluentActions.Invoking(() => NwsClient.ParseForecast(json))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*'temperature'*");
    }

    [Fact]
    public void Period_with_non_fahrenheit_temperature_unit_throws()
    {
        // Arrange — a °C value reported as °F is worse than a failure.
        var json = ForecastJson("""
            {
              "number": 1,
              "name": "This Hour",
              "startTime": "2026-11-16T13:00:00-06:00",
              "endTime": "2026-11-16T14:00:00-06:00",
              "isDaytime": true,
              "temperature": 14,
              "temperatureUnit": "C",
              "shortForecast": "Sunny"
            }
            """);

        // Act + Assert
        FluentActions.Invoking(() => NwsClient.ParseForecast(json))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*temperature unit 'C'*°F*");
    }

    [Fact]
    public void Period_missing_startTime_throws()
    {
        // Arrange — the offset-bearing startTime is load-bearing (the
        // today-window selector reads it per period); its absence cannot be
        // defaulted.
        var json = ForecastJson("""
            {
              "number": 1,
              "name": "This Hour",
              "endTime": "2026-11-16T14:00:00-06:00",
              "isDaytime": true,
              "temperature": 57,
              "temperatureUnit": "F",
              "shortForecast": "Sunny"
            }
            """);

        // Act + Assert
        FluentActions.Invoking(() => NwsClient.ParseForecast(json))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*'startTime'*");
    }

    [Fact]
    public void Points_response_without_properties_or_feed_urls_throws()
    {
        // Act + Assert — three contract-violation shapes, each a named
        // InvalidOperationException (not a NullReferenceException).
        FluentActions.Invoking(() => NwsClient.ParsePoints("""{ }"""))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*'properties'*");

        FluentActions.Invoking(() => NwsClient.ParsePoints(
                """{ "properties": { "forecastHourly": "https://api.weather.gov/gridpoints/TSA/34,84/forecast/hourly" } }"""))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*'forecast'*");

        FluentActions.Invoking(() => NwsClient.ParsePoints(
                """{ "properties": { "forecast": "https://api.weather.gov/gridpoints/TSA/34,84/forecast" } }"""))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*'forecastHourly'*");
    }

    [Fact]
    public void Malformed_json_throws_JsonException_for_every_feed()
    {
        // Arrange — actual garbage must surface as the serializer's own
        // exception type, not be wrapped or swallowed.
        const string garbage = "{ not json";

        // Act + Assert — one exception type across the three feeds, so Task 9
        // can catch System.Text.Json.JsonException as "upstream unusable".
        FluentActions.Invoking(() => NwsClient.ParsePoints(garbage))
            .Should().Throw<JsonException>();
        FluentActions.Invoking(() => NwsClient.ParseForecast(garbage))
            .Should().Throw<JsonException>();
        FluentActions.Invoking(() => NwsClient.ParseAlerts(garbage))
            .Should().Throw<JsonException>();
    }

    // -- helpers -----------------------------------------------------------

    /// <summary>Wraps period JSON in the feed envelope the parser unwraps.</summary>
    private static string ForecastJson(string periodJson) =>
        $$"""{ "properties": { "periods": [ {{periodJson}} ] } }""";
}
