namespace Portal.Core.Domain;

/// <summary>
/// Audit trail row (design.md §6): every role change is recorded regardless
/// of outcome. <see cref="OccurredAt"/> is always UTC.
/// </summary>
public class AuditLogEntry
{
    public int Id { get; set; }

    /// <summary>Keycloak <c>sub</c> claim of the acting user.</summary>
    public string ActorSub { get; set; } = string.Empty;

    /// <summary>What happened, e.g. "role.granted".</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>What it happened to, e.g. "weather" or "weather:user-123".</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>Optional extra context (previous role, request id, …).</summary>
    public string? Detail { get; set; }

    /// <summary>When the audited event occurred, in UTC.</summary>
    public DateTime OccurredAt { get; set; }
}
