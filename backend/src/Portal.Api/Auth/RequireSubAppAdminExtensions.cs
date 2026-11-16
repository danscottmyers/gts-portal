using Microsoft.AspNetCore.Authorization;

namespace Portal.Api.Auth;

/// <summary>
/// Minimal-API surface for the portal-admin policy (design.md §6, Task 7):
/// <code>
/// var roles = endpoints.MapGroup("/api/v1/subapps/&#123;key&#125;/roles");
/// roles.RequireSubAppAdmin();
/// </code>
/// The built policy first requires an authenticated caller — anonymous
/// requests are answered by the 401 challenge envelope — then enforces the
/// admin requirement via <see cref="SubAppRoleHandler"/>: seed admins pass
/// globally; anyone else must hold the effective Admin role on the sub-app
/// the ROUTE names. That is why the parameter is the route value's NAME and
/// not a literal key: these endpoints guard a parameterized route, so the
/// key exists only per request (the default matches the segment every
/// current route binds, <c>{key}</c>).
/// </summary>
public static class RequireSubAppAdminExtensions
{
    /// <summary>
    /// Requires the caller to be a portal admin or an effective Admin of the
    /// sub-app carried by the <c>&#123;key&#125;</c> route value.
    /// </summary>
    /// <param name="subAppKeyRouteValue">
    /// Name of the route value carrying the sub-app registry key. Only pass
    /// a value when the route binds the sub-app under a different segment
    /// name than the default.
    /// </param>
    public static TBuilder RequireSubAppAdmin<TBuilder>(
        this TBuilder builder,
        string subAppKeyRouteValue = SubAppAdminRequirement.DefaultRouteValueName)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(
            new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new SubAppAdminRequirement(subAppKeyRouteValue))
                .Build());
}
