using System.Globalization;
using Portal.Api.Auth;
using Portal.Api.Middleware;
using Portal.Core.Domain;
using Portal.Modules.Weather;

namespace Portal.Api.Endpoints;

/// <summary>
/// The weather sub-app's endpoints (design.md §7), mapped by the host but
/// owned by the module's service: every route sits under
/// <c>/api/v1/weather</c> and answers in the response envelope.
///
/// The per-sub-app role policy is applied ON THE ROUTE GROUP (weather Viewer
/// or better — the registry's default role grants every authenticated user),
/// so a route added to the group later is protected structurally, not by
/// remembering to decorate it. A future route needing a stricter role can
/// still add its own requirement per endpoint — authorization requirements
/// compose. Today none does.
///
/// Wire error codes (design.md §9 + the safe customer texts):
/// <list type="bullet">
/// <item><c>VALIDATION_ERROR</c> (400) — parameters failed bounds/format checks.</item>
/// <item><c>DOMAIN_UNSUPPORTED_LOCATION</c> (422) — NWS resolved no U.S. point.</item>
/// <item><c>UPSTREAM_UNAVAILABLE</c> (502) — the upstream failed and no
/// last-good report exists.</item>
/// </list>
/// </summary>
public static class WeatherEndpoints
{
    public static IEndpointConventionBuilder MapWeatherEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/weather");

        // Group-level, not per-endpoint: the policy is the group's structural
        // invariant. (It includes RequireAuthenticatedUser, so anonymous
        // callers are answered by the 401 challenge envelope.)
        group.RequireSubAppRole("weather", SubAppRole.Viewer);

        group.MapGet("/today", async (
            string? lat,
            string? lon,
            WeatherService weather,
            CancellationToken cancellationToken) =>
        {
            // Validation first (design.md §9: bounds-checked before any
            // upstream call), answered as an envelope — the query strings are
            // parsed here so unparseable input is a VALIDATION_ERROR rather
            // than the framework's bare 400.
            var validation = Coordinates.From(lat, lon);
            if (validation.Errors.Count > 0)
            {
                return Results.Extensions.FailEnvelope(
                    StatusCodes.Status400BadRequest,
                    WeatherErrorCodes.ValidationError,
                    WeatherErrorMessages.ValidationError,
                    validation.Errors);
            }

            var result = await weather.GetTodayReportAsync(
                validation.Latitude, validation.Longitude, cancellationToken);

            return result switch
            {
                WeatherTodaySuccess success => Results.Extensions.OkEnvelope(success.Report),
                WeatherTodayUnsupportedLocation => Results.Extensions.FailEnvelope(
                    StatusCodes.Status422UnprocessableEntity,
                    WeatherErrorCodes.DomainUnsupportedLocation,
                    WeatherErrorMessages.UnsupportedLocation),
                _ => UpstreamUnavailable(),
            };
        });

        group.MapGet("/search", async (
            string? q,
            WeatherService weather,
            CancellationToken cancellationToken) =>
        {
            // Trim, then judge: a whitespace-only query is a blank query.
            var query = q?.Trim() ?? string.Empty;
            if (query.Length == 0)
            {
                return Results.Extensions.FailEnvelope(
                    StatusCodes.Status400BadRequest,
                    WeatherErrorCodes.ValidationError,
                    WeatherErrorMessages.ValidationError,
                    new[] { new ValidationErrorDetail("q", "required") });
            }

            var result = await weather.SearchAsync(query, cancellationToken);

            return result switch
            {
                WeatherSearchSuccess success => Results.Extensions.OkEnvelope(success.Locations),
                _ => UpstreamUnavailable(),
            };
        });

        return group;
    }

    private static IResult UpstreamUnavailable() => Results.Extensions.FailEnvelope(
        StatusCodes.Status502BadGateway,
        WeatherErrorCodes.UpstreamUnavailable,
        WeatherErrorMessages.UpstreamUnavailable);
}

/// <summary>Wire error codes of the weather endpoints. Stable contract — the SPA switches on these.</summary>
public static class WeatherErrorCodes
{
    /// <summary>400 — a request parameter failed a format or bounds check.</summary>
    public const string ValidationError = "VALIDATION_ERROR";

    /// <summary>422 — the location is outside the NWS coverage area.</summary>
    public const string DomainUnsupportedLocation = "DOMAIN_UNSUPPORTED_LOCATION";

    /// <summary>502 — the upstream failed and nothing cached could serve instead.</summary>
    public const string UpstreamUnavailable = "UPSTREAM_UNAVAILABLE";
}

/// <summary>
/// The error standard's safe customer texts for the weather outcomes — the
/// only messages a client ever sees for them.
/// </summary>
public static class WeatherErrorMessages
{
    public const string ValidationError = "One or more request parameters are invalid.";

    public const string UnsupportedLocation = "Weather is available for U.S. locations only.";

    public const string UpstreamUnavailable =
        "We're having trouble connecting to our services. Please try again in a moment.";
}

/// <summary>
/// One validation failure as the wire carries it: the parameter name and why
/// it failed. A named shape (not an anonymous object) so the details contract
/// has one spelling — serialized as <c>{ field, reason }</c> by the
/// envelope's camelCase policy.
/// </summary>
public sealed record ValidationErrorDetail(string Field, string Reason);

/// <summary>
/// Parsed-and-validated query coordinates: parseable decimals (invariant
/// culture), latitude within [-90, 90] and longitude within [-180, 180].
/// Every offending field is reported — the SPA highlights both inputs at
/// once instead of fixing them one round-trip at a time.
/// </summary>
public sealed record Coordinates(double Latitude, double Longitude, IReadOnlyList<ValidationErrorDetail> Errors)
{
    public static Coordinates From(string? latText, string? lonText)
    {
        var errors = new List<ValidationErrorDetail>();
        var latitude = Validate(latText, "lat", minimum: -90, maximum: 90, errors);
        var longitude = Validate(lonText, "lon", minimum: -180, maximum: 180, errors);
        return new Coordinates(latitude, longitude, errors);
    }

    private static double Validate(
        string? text, string field, double minimum, double maximum, List<ValidationErrorDetail> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            errors.Add(new ValidationErrorDetail(field, "required"));
            return 0;
        }

        // Invariant culture with float styles: the decimal dot regardless of
        // the host's locale. NaN parses successfully, so it is excluded
        // explicitly (infinities fail the range check on their own).
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value))
        {
            errors.Add(new ValidationErrorDetail(field, "must be a decimal number"));
            return 0;
        }

        if (value < minimum || value > maximum)
        {
            errors.Add(new ValidationErrorDetail(field, $"outside [{minimum}, {maximum}]"));
            return 0;
        }

        return value;
    }
}
