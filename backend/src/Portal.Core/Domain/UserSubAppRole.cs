namespace Portal.Core.Domain;

/// <summary>
/// An explicit per-user role grant on one sub-app; overrides the sub-app's
/// DefaultRole (design.md §6). At most one row per (user, sub-app).
/// </summary>
public class UserSubAppRole
{
    public int Id { get; set; }

    /// <summary>Keycloak <c>sub</c> claim of the assigned user.</summary>
    public string UserSub { get; set; } = string.Empty;

    public int SubApplicationId { get; set; }

    public SubApplication SubApplication { get; set; } = null!;

    public SubAppRole Role { get; set; }
}
