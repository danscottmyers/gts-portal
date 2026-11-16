using Microsoft.AspNetCore.Authorization;
using Portal.Core.Domain;
using Portal.Core.Permissions;

namespace Portal.Api.Auth;

/// <summary>
/// Enforces <see cref="ISubAppRoleRequirement"/> (design.md §6): users listed
/// in config <c>Portal:SeedAdmins</c> are global portal admins and pass any
/// sub-app policy; everyone else must hold at least the requirement's minimum
/// effective role on the sub-app, resolved from the database through
/// <see cref="IRoleResolver"/>.
///
/// Effective-role results are memoized per request in
/// <see cref="HttpContext.Items"/> so an endpoint evaluates the resolver at
/// most once per (user, sub-app) — "per-request cached" per the design doc.
/// Minimal-API authorization policies surface the endpoint's
/// <see cref="HttpContext"/> as the authorization Resource, which is where
/// this handler reads claims from and stashes its cache — the standard
/// resource-based pattern, no <c>IHttpContextAccessor</c> needed.
/// </summary>
public sealed class SubAppRoleHandler(IRoleResolver roleResolver, IConfiguration configuration)
    : AuthorizationHandler<ISubAppRoleRequirement>
{
    private const string SeedAdminsConfigKey = "Portal:SeedAdmins";

    /// <summary>
    /// HttpContext.Items key of the per-request resolution cache. The value
    /// is a <c>Dictionary&lt;(SubAppKey, UserSub), SubAppRole?&gt;</c> — a
    /// null role means "resolved, no access" and is memoized too.
    /// </summary>
    private const string EffectiveRolesCacheKey = "Portal.Api.Auth.SubAppRoleHandler.EffectiveRoles";

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ISubAppRoleRequirement requirement)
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
        // grant is synthetic and never persisted.
        var seedAdmins = ParseSeedAdmins();
        if ((userSub is { } sub && seedAdmins.Contains(sub))
            || (preferredUsername is { } username && seedAdmins.Contains(username)))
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
        if (!cache.TryGetValue((requirement.SubAppKey, userSub), out var resolved))
        {
            resolved = await roleResolver.ResolveAsync(userSub, requirement.SubAppKey, http.RequestAborted);
            cache[(requirement.SubAppKey, userSub)] = resolved;
        }

        if (HoldsMinimum(resolved, requirement.MinimumRole))
        {
            context.Succeed(requirement);
        }
    }

    /// <summary>
    /// Parses <c>Portal:SeedAdmins</c> (semicolon-separated). Empty or
    /// missing config means no seed admins. Matching is exact and case
    /// sensitive per the config contract.
    /// </summary>
    private IReadOnlySet<string> ParseSeedAdmins() =>
        (configuration[SeedAdminsConfigKey] ?? string.Empty)
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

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
