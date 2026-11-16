using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly;

namespace Portal.Modules.Weather;

/// <summary>
/// One geocoded location as the search endpoint serves it (design.md §7:
/// address search is the fallback when geolocation is declined). The wire
/// names are pinned in the type — <c>{ label, lat, lon }</c> — so the SPA
/// contract does not depend on a naming policy.
/// </summary>
public sealed record GeocodedLocation(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon);

/// <summary>
/// Typed client over the US Census Geocoder (design.md §7: address search is
/// backend-proxied; decision 6: free, keyless, US-only — consistent with
/// NWS). Resolves one address line to at most <see cref="MaxResults"/>
/// candidate locations, each with a display label and coordinates.
/// </summary>
public sealed class CensusGeocoderClient
{
    /// <summary>Name of the typed HttpClient this client is registered under
    /// (its resilience chain attaches to the named client — see
    /// <see cref="CensusGeocoderResilience"/>).</summary>
    public const string HttpClientName = "census-geocoder";

    /// <summary>The endpoint returns at most five candidates — an address
    /// search is a picker, not a result list (task spec: "Return top 5").</summary>
    internal const int MaxResults = 5;

    private const string Benchmark = "Public_AR_Current";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly WeatherOptions _options;

    public CensusGeocoderClient(HttpClient httpClient, IOptions<WeatherOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;
    }

    /// <summary>Resolves an address line into at most
    /// <see cref="MaxResults"/> locations, in the geocoder's own relevance
    /// order. An empty match list is a SUCCESS (the address simply resolves
    /// to nothing).</summary>
    /// <exception cref="ArgumentException">A blank address is a caller bug —
    /// the endpoint validates before calling.</exception>
    /// <exception cref="InvalidOperationException">A 200 body that violates
    /// the geocoder contract (no <c>result</c>/<c>addressMatches</c> block,
    /// or a match without coordinates).</exception>
    public async Task<IReadOnlyList<GeocodedLocation>> SearchAsync(
        string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new ArgumentException("The address to geocode is required.", nameof(address));
        }

        var json = await SendAsync(BuildUri(address), cancellationToken);
        return Parse(json).Take(MaxResults).ToList();
    }

    /// <summary>
    /// Parses a Census Geocoder response into locations, preserving feed
    /// order. Coordinate mapping: Census emits <c>coordinates.x</c> =
    /// longitude and <c>coordinates.y</c> = latitude.
    /// </summary>
    internal static IReadOnlyList<GeocodedLocation> Parse(string json)
    {
        var dto = JsonSerializer.Deserialize<CensusGeocoderResponseDto>(json, Json)
            ?? throw new InvalidOperationException("Census Geocoder response was empty.");

        var result = dto.Result
            ?? throw new InvalidOperationException("Census Geocoder response is missing 'result'.");

        var matches = result.AddressMatches
            ?? throw new InvalidOperationException(
                "Census Geocoder response is missing 'addressMatches'.");

        return matches.Select(ToLocation).ToList();
    }

    private static GeocodedLocation ToLocation(CensusAddressMatchDto match)
    {
        var label = match.MatchedAddress
            ?? throw new InvalidOperationException(
                "Census Geocoder address match is missing 'matchedAddress'.");
        var coordinates = match.Coordinates
            ?? throw new InvalidOperationException(
                "Census Geocoder address match is missing 'coordinates'.");
        var latitude = coordinates.Y
            ?? throw new InvalidOperationException(
                "Census Geocoder address match is missing 'coordinates.y'.");
        var longitude = coordinates.X
            ?? throw new InvalidOperationException(
                "Census Geocoder address match is missing 'coordinates.x'.");

        return new GeocodedLocation(label, latitude, longitude);
    }

    /// <summary>The one-line-address lookup with the current benchmark —
    /// a fixed shape, so the query is built here rather than left to callers.</summary>
    private Uri BuildUri(string address) => new(
        new Uri(_options.GeocoderBaseUrl),
        $"geocoder/locations/onelineaddress" +
        $"?address={Uri.EscapeDataString(address)}" +
        $"&benchmark={Benchmark}&format=json");

    private async Task<string> SendAsync(Uri url, CancellationToken cancellationToken)
    {
        // Same budget discipline as the NWS client: the per-request timeout
        // spans the resilience retry, and links the caller's cancellation so
        // an aborted request stops immediately.
        using var timeoutCts = _options.GeocoderTimeoutSeconds > 0
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        timeoutCts?.CancelAfter(TimeSpan.FromSeconds(_options.GeocoderTimeoutSeconds));
        var effectiveToken = timeoutCts?.Token ?? cancellationToken;

        using var response = await _httpClient.GetAsync(url, effectiveToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(effectiveToken);
    }
}

/// <summary>
/// Polly resilience for the Census Geocoder HttpClient: ONE retry and no
/// circuit breaker. A search is an interactive fallback (a user picked
/// "search" after geolocation failed), so a short patience is right and the
/// breaker's fast-fail would add failure modes nothing consumes. Transient =
/// network errors, 408 and 5xx (the <c>HandleTransientHttpError</c>
/// predicate); retry delay is zero, mirroring <c>NwsResilience</c>.
/// </summary>
public static class CensusGeocoderResilience
{
    /// <summary>Transient failures are retried once per request.</summary>
    public const int MaxRetries = 1;

    /// <summary>Immediate retry — keeps the search responsive and test runs fast.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.Zero;

    public static IHttpClientBuilder AddGeocoderResilience(this IHttpClientBuilder builder) => builder
        .AddTransientHttpErrorPolicy(policy => policy.WaitAndRetryAsync(
            retryCount: MaxRetries,
            sleepDurationProvider: _ => RetryDelay));
}

// -- Wire DTOs --------------------------------------------------------------

/// <summary>Wire shape of the geocoder's <c>locations/onelineaddress</c> response.</summary>
public sealed class CensusGeocoderResponseDto
{
    [JsonPropertyName("result")]
    public CensusResultDto? Result { get; init; }
}

/// <summary>The result block; <c>addressMatches</c> is the part this client consumes.</summary>
public sealed class CensusResultDto
{
    [JsonPropertyName("addressMatches")]
    public List<CensusAddressMatchDto>? AddressMatches { get; init; }
}

/// <summary>One geocode candidate: the display label plus its coordinates.</summary>
public sealed class CensusAddressMatchDto
{
    [JsonPropertyName("matchedAddress")]
    public string? MatchedAddress { get; init; }

    [JsonPropertyName("coordinates")]
    public CensusCoordinatesDto? Coordinates { get; init; }
}

/// <summary>Census coordinate pair: <c>x</c> is longitude, <c>y</c> is latitude.</summary>
public sealed class CensusCoordinatesDto
{
    [JsonPropertyName("x")]
    public double? X { get; init; }

    [JsonPropertyName("y")]
    public double? Y { get; init; }
}
