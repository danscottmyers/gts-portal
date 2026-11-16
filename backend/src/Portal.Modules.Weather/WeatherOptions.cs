using System.ComponentModel.DataAnnotations;

namespace Portal.Modules.Weather;

/// <summary>
/// Weather sub-app options (design.md §11: config values come from
/// configuration providers only — user-secrets locally, Key Vault on P6M).
/// Bound from the "Weather" configuration section; no secrets involved.
/// Validated at host startup (<c>ValidateDataAnnotations</c> +
/// <c>ValidateOnStart</c> in <see cref="WeatherModule.AddWeatherModule"/>),
/// so a missing <see cref="NwsUserAgent"/> fails the boot rather than the
/// first request.
/// </summary>
public sealed class WeatherOptions
{
    /// <summary>Configuration section the options bind from.</summary>
    public const string SectionName = "Weather";

    /// <summary>
    /// NWS API base address, origin-only (scheme + host + optional port). A
    /// path component would be discarded by <c>new Uri(base, relative)</c>
    /// when the client resolves its relative paths. Overridable so tests and
    /// non-production environments can point at a stub without code changes.
    /// </summary>
    public string BaseUrl { get; set; } = "https://api.weather.gov";

    /// <summary>
    /// Identifying User-Agent the NWS API policy requires on every request
    /// (config key <c>Weather:NwsUserAgent</c>, exactly as design.md §11
    /// specifies). Mandatory: options validation fails the host at startup
    /// when unset, and the client fails loudly at first use as a backstop.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    public string NwsUserAgent { get; set; } = string.Empty;

    /// <summary>
    /// Per-request budget in seconds for NWS calls; 10s balances a slow
    /// upstream against keeping the endpoint responsive. Zero or negative
    /// disables the cap.
    /// </summary>
    [Range(0, 120)]
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// US Census Geocoder base address, origin-only. Overridable for tests
    /// and non-production environments, like <see cref="BaseUrl"/>. No API
    /// key is involved (design.md decision 6: the geocoder is free and
    /// keyless).
    /// </summary>
    public string GeocoderBaseUrl { get; set; } = "https://geocoding.geo.census.gov";

    /// <summary>
    /// Per-request budget in seconds for geocoder calls; 5s — address search
    /// is an interactive fallback, so it must stay snappy. Zero or negative
    /// disables the cap.
    /// </summary>
    [Range(0, 120)]
    public int GeocoderTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// How long the ASSEMBLED today report is served from memory before the
    /// upstream feeds are consulted again (design.md §7: "forecasts cached
    /// 10 min"). Zero disables fresh-report caching — every request goes
    /// upstream; the last-good entry still serves on failure. Exposed for
    /// environment tuning and the stale-serve tests.
    /// </summary>
    [Range(0, 86400)]
    public int ReportCacheSeconds { get; set; } = 600;
}
