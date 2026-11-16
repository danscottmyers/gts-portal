using System.Security.Claims;
using Portal.Api.Auth;
using Portal.Api.Middleware;
using Portal.Core.Domain;
using Portal.Core.Permissions;

namespace Portal.Api.Endpoints;

/// <summary>
/// <c>GET /api/v1/me</c> — the authenticated caller's identity, effective
/// roles and portal-admin flag (design.md §6): the bootstrap data the SPA's
/// Home screen filters the sub-app registry on and PermissionGuard keys off.
/// Roles come from the portal DB for ENABLED sub-apps the user holds ANY
/// effective role on — default-role access included, so a fresh Keycloak
/// user still sees the sub-apps granted to everyone. Stored
/// <see cref="SubAppRole.None"/> rows are bad seed data and filtered, never
/// serialized as "none". <c>isPortalAdmin</c> surfaces the synthetic
/// config-declared grant (<see cref="SeedAdminMatcher"/>) — it exists only
/// at policy time, so /me is where the SPA learns about it.
/// </summary>
public static class MeEndpoints
{
    public static IEndpointConventionBuilder MapMeEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/v1/me", async (
            ClaimsPrincipal user,
            IRoleResolver roleResolver,
            SeedAdminMatcher seedAdminMatcher,
            CancellationToken cancellationToken) =>
        {
            // The role model keys everything by the Keycloak subject; an
            // authenticated principal without one is unusable — answer the
            // 401 envelope rather than crash or leak a 500.
            var sub = user.FindFirst("sub")?.Value;
            if (string.IsNullOrWhiteSpace(sub))
            {
                return Results.Extensions.FailEnvelope(
                    StatusCodes.Status401Unauthorized,
                    AuthErrorCodes.Unauthenticated,
                    AuthErrorMessages.Unauthenticated);
            }

            var preferredUsername = user.FindFirst("preferred_username")?.Value;
            var effectiveRoles = await roleResolver.GetEffectiveRolesAsync(sub, cancellationToken);

            var response = new MeResponse(
                sub,
                preferredUsername,
                seedAdminMatcher.IsSeedAdmin(sub, preferredUsername),
                [.. effectiveRoles
                    .Where(role => role.Value != SubAppRole.None)
                    .OrderBy(role => role.Key, StringComparer.Ordinal)
                    .Select(role => new MeSubAppRole(role.Key, RoleWireName(role.Value)))]);

            return Results.Extensions.OkEnvelope(response);
        }).RequireAuthorization();

    /// <summary>
    /// The wire vocabulary for roles is lowercase ("viewer" | "contributor" |
    /// "admin"), matching design.md §6 and the database rows' names.
    /// </summary>
    private static string RoleWireName(SubAppRole role) => role.ToString().ToLowerInvariant();
}

/// <summary>Response body of <c>GET /api/v1/me</c> (serialized camelCase).</summary>
public sealed record MeResponse(
    string Sub,
    string? PreferredUsername,
    bool IsPortalAdmin,
    IReadOnlyList<MeSubAppRole> Roles);

/// <summary>One entry of /me's roles array.</summary>
public sealed record MeSubAppRole(string SubAppKey, string Role);
