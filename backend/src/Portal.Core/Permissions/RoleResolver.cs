using Microsoft.EntityFrameworkCore;
using Portal.Core.Data;
using Portal.Core.Domain;

namespace Portal.Core.Permissions;

/// <summary>
/// The effective-role rule from design.md §6: the highest explicit
/// <see cref="UserSubAppRole"/> row wins; otherwise the sub-app's default
/// role applies; otherwise no access. Missing or disabled sub-apps never
/// grant access. Deliberately cache-free — per-request memoization belongs
/// to the layer that consumes the resolver.
/// </summary>
public sealed class RoleResolver(PortalDbContext db) : IRoleResolver
{
    public async Task<SubAppRole?> ResolveAsync(string userSub, string subAppKey, CancellationToken cancellationToken = default)
    {
        // Reject wiring bugs loudly before any database call: a blank subject
        // or key would otherwise fall through to DefaultRole (or null) and
        // silently grant or deny access.
        if (string.IsNullOrWhiteSpace(userSub))
        {
            throw new ArgumentException("The Keycloak subject of the user is required.", nameof(userSub));
        }

        if (string.IsNullOrWhiteSpace(subAppKey))
        {
            throw new ArgumentException("The sub-app registry key is required.", nameof(subAppKey));
        }

        var subApp = await db.SubApplications
            .SingleOrDefaultAsync(s => s.Key == subAppKey, cancellationToken);

        if (subApp is null || !subApp.Enabled)
        {
            return null;
        }

        var explicitRole = await db.UserSubAppRoles
            .Where(r => r.UserSub == userSub && r.SubApplicationId == subApp.Id)
            .OrderByDescending(r => r.Role)
            .Select(r => (SubAppRole?)r.Role)
            .FirstOrDefaultAsync(cancellationToken);

        return explicitRole ?? subApp.DefaultRole;
    }

    /// <inheritdoc cref="IRoleResolver.GetEffectiveRolesAsync"/>
    public async Task<IReadOnlyDictionary<string, SubAppRole>> GetEffectiveRolesAsync(string userSub, CancellationToken cancellationToken = default)
    {
        // Same wiring-bug guard as ResolveAsync: a blank subject must never
        // reach the database and silently produce an empty (all-deny) map.
        if (string.IsNullOrWhiteSpace(userSub))
        {
            throw new ArgumentException("The Keycloak subject of the user is required.", nameof(userSub));
        }

        // Two queries beat a JOIN for clarity at portal scale: the whole
        // registry is one small table, and explicit grants per user are few.
        var enabledSubApps = await db.SubApplications
            .Where(s => s.Enabled)
            .ToListAsync(cancellationToken);

        var explicitRoles = await db.UserSubAppRoles
            .Where(r => r.UserSub == userSub)
            .ToListAsync(cancellationToken);

        var effective = new Dictionary<string, SubAppRole>();

        foreach (var subApp in enabledSubApps)
        {
            var explicitRole = explicitRoles
                .Where(r => r.SubApplicationId == subApp.Id)
                .Select(r => (SubAppRole?)r.Role)
                .OrderByDescending(r => r)
                .FirstOrDefault();

            var role = explicitRole ?? subApp.DefaultRole;

            // The None filter lives HERE — the single choke point every
            // consumer (GET /api/v1/me, GET /api/v1/subapps) shares. A stored
            // SubAppRole.None row is bad seed data: it wins over the
            // sub-app's default (the same precedence ResolveAsync applies,
            // whose callers treat None as deny) and must never surface as a
            // role, so the sub-app is omitted entirely.
            if (role is { } granted && granted != SubAppRole.None)
            {
                effective[subApp.Key] = granted;
            }
        }

        return effective;
    }
}
