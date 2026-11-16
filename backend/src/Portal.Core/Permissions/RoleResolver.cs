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
}
