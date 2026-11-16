using Microsoft.AspNetCore.Authorization;
using Portal.Core.Domain;

namespace Portal.Api.Auth;

/// <summary>
/// Minimal-API surface for the per-sub-app role policy (design.md §6):
/// <code>
/// app.MapGet("/api/v1/weather/today", () => ...)
///     .RequireSubAppRole("weather", SubAppRole.Viewer);
/// </code>
/// The built policy first requires an authenticated caller — anonymous
/// requests are answered by the 401 challenge envelope — then enforces the
/// effective-role requirement, which fails into the 403 forbidden envelope.
/// </summary>
public static class RequireSubAppRoleExtensions
{
    /// <summary>
    /// Requires the caller to hold at least <paramref name="minimumRole"/>
    /// on the <paramref name="subAppKey"/> sub-app.
    /// </summary>
    public static TBuilder RequireSubAppRole<TBuilder>(
        this TBuilder builder,
        string subAppKey,
        SubAppRole minimumRole)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(
            new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new SubAppRoleRequirement(subAppKey, minimumRole))
                .Build());
}
