namespace Portal.Core.Time;

/// <summary>
/// Source of "now" for time-sensitive logic. Injectable so tests pin exact
/// instants (design.md §9: "today" is always computed server-side — the
/// device clock is never trusted, and wall-clock dependence makes tests
/// nondeterministic). Lives in Core so every layer shares ONE clock
/// abstraction — the weather module's <c>IClock</c> moved here in Task 7,
/// when the portal's own audit timestamps needed the same seam.
/// </summary>
public interface IClock
{
    /// <summary>The current instant, always <see cref="DateTimeKind.Utc"/>.</summary>
    DateTime UtcNow { get; }
}

/// <summary>Production clock over <see cref="DateTime.UtcNow"/>.</summary>
public sealed class SystemClock : IClock
{
    /// <summary>Shared stateless instance for default wiring.</summary>
    public static readonly SystemClock Instance = new();

    public DateTime UtcNow => DateTime.UtcNow;
}
