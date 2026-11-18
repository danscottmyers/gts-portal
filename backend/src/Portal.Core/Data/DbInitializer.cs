using Microsoft.EntityFrameworkCore;
using Portal.Core.Domain;
using Portal.Core.SeedData;

namespace Portal.Core.Data;

/// <summary>
/// Startup seeding of the portal database (design.md §5: the
/// <c>sub_applications</c> table is the source of truth;
/// <see cref="SubAppRegistry"/> is its initial content). Deliberately
/// INSERT-IF-MISSING only, keyed by the sub-app key:
/// <list type="bullet">
/// <item>Idempotent across restarts — a second run inserts nothing.</item>
/// <item>Never overwrites an existing row — the database is the source of
/// truth once populated; an operator may have disabled or renamed a sub-app
/// and seeding must not undo that.</item>
/// <item>Tolerates an empty database: rows are simply inserted when the
/// table exists, and callers own the failure policy when it does not. The
/// API host applies migrations AHEAD of this call
/// (<c>RegistrySeedHostedService</c>), so on every real path the table
/// already exists when seeding runs.</item>
/// </list>
/// Invoked at host startup by the API host's registry-seed hosted service.
/// </summary>
public static class DbInitializer
{
    /// <summary>Inserts every <see cref="SubAppRegistry"/> row whose key is
    /// not yet present. Saves nothing when there is nothing to insert.</summary>
    public static async Task SeedAsync(
        PortalDbContext db, CancellationToken cancellationToken = default)
    {
        // The registry is one small table; loading the existing keys is
        // cheaper than per-row existence checks and keeps the whole seed
        // race-free enough for a once-per-boot path.
        var existingKeys = await db.SubApplications
            .Select(app => app.Key)
            .ToListAsync(cancellationToken);

        var missing = SubAppRegistry.SubApplications
            .Where(app => !existingKeys.Contains(app.Key))
            .ToList();

        if (missing.Count == 0)
        {
            return;
        }

        db.SubApplications.AddRange(missing);
        await db.SaveChangesAsync(cancellationToken);
    }
}
