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

    /// <summary>
    /// Returns the user's effective role on every enabled sub-app they have
    /// ANY access to — explicit grants first, each sub-app's default role
    /// otherwise (design.md §6). Sub-apps that are missing, disabled, or
    /// grant the user nothing are omitted, and a stored
    /// <see cref="SubAppRole.None"/> row is treated as no access (the single
    /// None-filter choke point: neither <c>GET /api/v1/me</c> nor
    /// <c>GET /api/v1/subapps</c> can ever surface it). This is the
    /// Home-screen bootstrap query behind <c>GET /api/v1/me</c>. Iteration
    /// order of the result is not specified; consumers sort if presentation
    /// requires it.
    /// </summary>
    /// <param name="userSub">Keycloak <c>sub</c> claim of the user.</param>
    /// <param name="cancellationToken">Cancels the database queries.</param>
    /// <exception cref="ArgumentException">
    /// When <paramref name="userSub"/> is null or whitespace — a wiring bug,
    /// rejected before any database call.
    /// </exception>
    Task<IReadOnlyDictionary<string, SubAppRole>> GetEffectiveRolesAsync(string userSub, CancellationToken cancellationToken = default);
}
