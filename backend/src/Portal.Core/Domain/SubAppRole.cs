namespace Portal.Core.Domain;

/// <summary>
/// Effective role a user holds on a sub-app. Ordinal order encodes the
/// hierarchy — Admin ⊃ Contributor ⊃ Viewer: a higher value implies every
/// lower one (design.md §6).
/// </summary>
public enum SubAppRole
{
    None = 0,
    Viewer = 1,
    Contributor = 2,
    Admin = 3,
}

/// <summary>Capability checks over the role hierarchy.</summary>
public static class SubAppRoleExtensions
{
    /// <summary>Can read the sub-app (Viewer or above).</summary>
    public static bool CanView(this SubAppRole role) => role >= SubAppRole.Viewer;

    /// <summary>Can add or change content (Contributor or above).</summary>
    public static bool CanContribute(this SubAppRole role) => role >= SubAppRole.Contributor;

    /// <summary>Can manage the sub-app and its role assignments (Admin only).</summary>
    public static bool CanAdminister(this SubAppRole role) => role >= SubAppRole.Admin;
}
