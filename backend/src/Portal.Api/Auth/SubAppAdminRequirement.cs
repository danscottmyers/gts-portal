using Microsoft.AspNetCore.Authorization;

namespace Portal.Api.Auth;

/// <summary>
/// Requirement for the portal-admin endpoints (design.md §6: "portal admin,
/// or admin of that sub-app"): the caller must be a seed admin
/// (<see cref="SeedAdminMatcher"/>) or hold the effective Admin role on the
/// sub-app the route names. Enforced by <see cref="SubAppRoleHandler"/>,
/// which resolves the key from the HTTP route values at policy time —
/// unlike <see cref="ISubAppRoleRequirement"/>, whose key is a wiring-time
/// literal, these routes are parameterized (<c>/subapps/&#123;key&#125;/roles</c>)
/// so the key only exists per request.
/// </summary>
public interface ISubAppAdminRequirement : IAuthorizationRequirement
{
    /// <summary>
    /// Name of the route value that carries the sub-app registry key
    /// ("key" for every current route).
    /// </summary>
    string SubAppKeyRouteValue { get; }
}

/// <summary>
/// The imperative form of the admin requirement. A blank route-value name is
/// a wiring bug rejected at construction (the same loud-guard posture
/// <see cref="SubAppRoleRequirement"/> takes); a request whose route carries
/// no value for the name fails CLOSED in the handler — a missing key can
/// never grant.
/// </summary>
public sealed record SubAppAdminRequirement : ISubAppAdminRequirement
{
    /// <summary>The route segment the roles-management endpoints bind the sub-app key from.</summary>
    public const string DefaultRouteValueName = "key";

    public SubAppAdminRequirement(string subAppKeyRouteValue = DefaultRouteValueName)
    {
        if (string.IsNullOrWhiteSpace(subAppKeyRouteValue))
        {
            throw new ArgumentException(
                "The route value name that carries the sub-app key is required.",
                nameof(subAppKeyRouteValue));
        }

        SubAppKeyRouteValue = subAppKeyRouteValue;
    }

    /// <inheritdoc cref="ISubAppAdminRequirement.SubAppKeyRouteValue"/>
    public string SubAppKeyRouteValue { get; }
}
