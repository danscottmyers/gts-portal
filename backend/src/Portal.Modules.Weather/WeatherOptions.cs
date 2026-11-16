using System.ComponentModel.DataAnnotations;

namespace Portal.Modules.Weather;

/// <summary>
/// Weather sub-app options (design.md §11: config values come from
/// configuration providers only — user-secrets locally, Key Vault on P6M).
/// Bound from the "Weather" configuration section; no secrets involved.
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
    /// (config key <c>Weather:NwsUserAgent</c>). Mandatory: the client fails
    /// loudly at first use when unset, and the attribute documents the
    /// contract for options validation wiring.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    public string UserAgent { get; set; } = string.Empty;

    /// <summary>
    /// Per-request budget in seconds; 10s balances a slow upstream against
    /// keeping the endpoint responsive. Zero or negative disables the cap.
    /// </summary>
    [Range(0, 120)]
    public int TimeoutSeconds { get; set; } = 10;
}
