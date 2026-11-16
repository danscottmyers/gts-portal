using Microsoft.AspNetCore.Authorization;
using Portal.Core.Domain;
using Portal.Core.Permissions;

namespace Portal.Api.Auth;

/// <summary>
/// Enforces <see cref="ISubAppRoleRequirement"/> (design.md §6) and
/// <see cref="ISubAppAdminRequirement"/> (design.md §6, Task 7): seed admins
/// (<see cref="SeedAdminMatcher"/>) are global portal admins and pass any
/// sub-app policy; everyone else must hold the requirement's minimum
/// effective role on the sub-app, resolved from the database through
/// <see cref="IRoleResolver"/>. The admin requirement is the same flow with
/// the minimum pinned at Admin and the sub-app key read from the HTTP route
/// values (the roles-management routes are parameterized), so one handler
/// serves both shapes and cannot drift.
///
/// The framework's generic <c>AuthorizationHandler&lt;T&gt;</c> base
/// parameterizes exactly ONE requirement type (its two-generic form pairs
/// requirements rather than adding a second kind), so this handler
/// implements <see cref="IAuthorizationHandler"/> directly and dispatches by
/// requirement type — the same shape the base class implements internally.
///
/// Effective-role results are memoized per request in
/// <see cref="HttpContext.Items"/> so an endpoint evaluates the resolver at
/// most once per (user, sub-app) — "per-request cached" per the design doc,
/// and shared across the two requirement types so composed policies on the
/// same request still resolve once. Minimal-API authorization policies
/// surface the endpoint's <see cref="HttpContext"/> as the authorization
/// Resource, which is where this handler reads claims from and stashes its
/// cache — the standard resource-based pattern, no
/// <c>IHttpContextAccessor</c> needed.
/// </summary>
public sealed class SubAppRoleHandler(IRoleResolver roleResolver, SeedAdminMatcher seedAdminMatcher)
    : IAuthorizationHandler
{
    /// <summary>
    /// HttpContext.Items key of the per-request resolution cache. The value
    /// is a <c>Dictionary&lt;(SubAppKey, UserSub), SubAppRole?&gt;</c> — a
    /// null role means "resolved, no access" and is memoized too.
    /// </summary>
    private const string EffectiveRolesCacheKey = "Portal.Api.Auth.SubAppRoleHandler.EffectiveRoles";

    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        foreach (var requirement in context.Requirements)
        {
            switch (requirement)
            {
                case ISubAppRoleRequirement roleRequirement:
                    await EvaluateAsync(
                        context, requirement, roleRequirement.SubAppKey, roleRequirement.MinimumRole);
                    break;

                case ISubAppAdminRequirement adminRequirement:
                    // The sub-app key comes from the route, not from wiring:
                    // these policies guard parameterized routes
                    // (/subapps/{key}/roles). No route value — or a blank
                    // one — fails closed without a database call: a missing
                    // key can never grant.
                    if (context.Resource is HttpContext routeContext)
                    {
                        var routeKey = routeContext
                            .Request.RouteValues[adminRequirement.SubAppKeyRouteValue]?
                            .ToString();
                        if (!string.IsNullOrWhiteSpace(routeKey))
                        {
                            await EvaluateAsync(
                                context, requirement, routeKey, SubAppRole.Admin);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// The shared evaluation flow: seed-admin short-circuit, the subject
    /// guard, the memoized effective-role resolution and the minimum-role
    /// comparison.
    /// </summary>
    private async Task EvaluateAsync(
        AuthorizationHandlerContext context,
        IAuthorizationRequirement requirement,
        string subAppKey,
        SubAppRole minimumRole)
    {
        if (context.Resource is not HttpContext http)
        {
            // Minimal-API policies always supply the HttpContext as the
            // resource; anything else is not this handler's call, so the
            // requirement stays pending (which denies).
            return;
        }

        // MapInboundClaims=false keeps the raw Keycloak claim names.
        var userSub = http.User.FindFirst("sub")?.Value;
        var preferredUsername = http.User.FindFirst("preferred_username")?.Value;

        // Bootstrap portal admins: the config may list GUID subs, usernames,
        // or both. Matching at policy time — instead of writing rows at
        // startup — handles both shapes (user_sub_app_roles keys by GUID
        // sub), is idempotent across restarts, and needs no write path. The
        // grant is synthetic and never persisted. Seed admins intentionally
        // retain access to disabled sub-apps too: they administer the
        // portal, and the resolver's fail-closed invariant applies to
        // regular users only.
        if (seedAdminMatcher.IsSeedAdmin(userSub, preferredUsername))
        {
            context.Succeed(requirement);
            return;
        }

        if (string.IsNullOrWhiteSpace(userSub))
        {
            // JWT validation should have required a subject; an authenticated
            // principal without one cannot be matched to any role row. Deny
            // quietly — no crash, no database call.
            return;
        }

        var cache = EffectiveRolesCache(http);
        if (!cache.TryGetValue((subAppKey, userSub), out var resolved))
        {
            resolved = await roleResolver.ResolveAsync(userSub, subAppKey, http.RequestAborted);
            cache[(subAppKey, userSub)] = resolved;
        }

        if (HoldsMinimum(resolved, minimumRole))
        {
            context.Succeed(requirement);
        }
    }

    private static Dictionary<(string SubAppKey, string UserSub), SubAppRole?> EffectiveRolesCache(HttpContext http)
    {
        if (http.Items.TryGetValue(EffectiveRolesCacheKey, out var boxed)
            && boxed is Dictionary<(string, string), SubAppRole?> cache)
        {
            return cache;
        }

        cache = [];
        http.Items[EffectiveRolesCacheKey] = cache;
        return cache;
    }

    /// <summary>
    /// Maps the requirement's minimum role onto the resolver's effective
    /// role: viewer → CanView, contributor → CanContribute, admin →
    /// CanAdminister — the hierarchy Admin ⊃ Contributor ⊃ Viewer. The
    /// requirement constructor already rejects a None/unknown minimum, so
    /// the default arm is an unreachable defensive case.
    /// </summary>
    private static bool HoldsMinimum(SubAppRole? resolved, SubAppRole minimum) => minimum switch
    {
        SubAppRole.Viewer => resolved?.CanView() == true,
        SubAppRole.Contributor => resolved?.CanContribute() == true,
        SubAppRole.Admin => resolved?.CanAdminister() == true,
        _ => false,
    };
}
