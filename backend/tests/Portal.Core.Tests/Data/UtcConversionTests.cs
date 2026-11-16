using FluentAssertions;
using Portal.Core.Data;

namespace Portal.Core.Tests.Data;

/// <summary>
/// Pins the write-side UTC contract for audit timestamps
/// (<see cref="Portal.Core.Data.PortalDbContext"/>, OccurredAt). Pure unit
/// tests over the conversion logic — no database. Npgsql 8 rejects non-UTC
/// values for `timestamp with time zone` columns, so every kind must map to
/// a Kind=Utc value with the instant preserved.
/// </summary>
public class UtcConversionTests
{
    private static readonly DateTime SampleUtc = new(2026, 11, 16, 12, 30, 45, DateTimeKind.Utc);

    [Fact]
    public void Utc_values_pass_through_unchanged()
    {
        // Act
        var result = PortalDbContext.NormalizeOnWrite(SampleUtc);

        // Assert — same instant, Kind stays Utc.
        result.Ticks.Should().Be(SampleUtc.Ticks);
        result.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Local_values_convert_to_the_same_utc_instant()
    {
        // Arrange — the fixed UTC instant projected to the machine's local
        // time zone: same instant, Kind=Local. (A literal fixed wall-clock
        // date cannot be asserted against a fixed UTC instant without
        // knowing the machine's offset.)
        var local = SampleUtc.ToLocalTime();

        // Act
        var result = PortalDbContext.NormalizeOnWrite(local);

        // Assert — same instant back, now marked Utc.
        result.Should().Be(SampleUtc);
        result.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Unspecified_values_are_marked_utc_without_shifting()
    {
        // Arrange — kindless value (e.g. `default(DateTime)`-style code or an
        // unset property). Npgsql would reject it for
        // `timestamp with time zone`; the contract treats it as UTC.
        var unspecified = new DateTime(2026, 11, 16, 12, 30, 45, DateTimeKind.Unspecified);

        // Act
        var result = PortalDbContext.NormalizeOnWrite(unspecified);

        // Assert — same ticks (no shift), Kind now explicitly Utc.
        result.Ticks.Should().Be(unspecified.Ticks);
        result.Kind.Should().Be(DateTimeKind.Utc);
    }
}
