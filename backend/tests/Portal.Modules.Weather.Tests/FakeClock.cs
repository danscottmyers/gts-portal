using System.Globalization;
using Portal.Modules.Weather.Time;

namespace Portal.Modules.Weather.Tests;

/// <summary>
/// Fixed-instant clock: makes every time-dependent behavior (the "today"
/// window, current-period selection, alert expiry) deterministic under test.
/// Instants are parsed from ISO 8601 strings so the UTC kind is explicit.
/// </summary>
internal sealed class FakeClock : IClock
{
    public FakeClock(DateTime utcNow) =>
        UtcNow = utcNow.Kind switch
        {
            DateTimeKind.Utc => utcNow,
            _ => throw new ArgumentException("Fake instants must be UTC.", nameof(utcNow)),
        };

    public DateTime UtcNow { get; }

    /// <summary>Clock pinned at an ISO 8601 instant (e.g. "2026-11-16T19:45:00Z").</summary>
    public static FakeClock At(string isoUtc) => new(DateTime.Parse(
        isoUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));
}
