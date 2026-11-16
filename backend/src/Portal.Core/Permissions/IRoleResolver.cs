using Portal.Core.Domain;

namespace Portal.Core.Permissions;

/// <summary>
/// Resolves a user's effective role on a sub-app — the security core of the
/// portal (design.md §6). A null result means no access.
/// </summary>
public interface IRoleResolver
{
    /// <summary>
    /// Returns the user's effective role on the named sub-app, or null when
    /// they have none: the sub-app is missing or disabled, or they hold no
    /// explicit role and the sub-app defines no default.
    /// </summary>
    /// <param name="userSub">Keycloak <c>sub</c> claim of the user.</param>
    /// <param name="subAppKey">Registry key of the sub-app, e.g. "weather".</param>
    /// <param name="cancellationToken">Cancels the database queries.</param>
    /// <exception cref="ArgumentException">
    /// When <paramref name="userSub"/> or <paramref name="subAppKey"/> is
    /// null or whitespace — a wiring bug, rejected before any database call.
    /// </exception>
    Task<SubAppRole?> ResolveAsync(string userSub, string subAppKey, CancellationToken cancellationToken = default);
}
