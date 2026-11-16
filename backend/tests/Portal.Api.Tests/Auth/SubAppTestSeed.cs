using Microsoft.EntityFrameworkCore;
using Portal.Core.Data;
using Portal.Core.Domain;

namespace Portal.Api.Tests.Auth;

/// <summary>
/// Idempotent fixture seeding shared by the test factories. Program's
/// registry-seed hosted service (Task 7) may have inserted the
/// <see cref="Portal.Core.SeedData.SubAppRegistry"/> rows before a factory's
/// own seeding runs, so fixtures are keyed by registry KEY — add the row when
/// missing, align its test-relevant columns when present — instead of
/// assuming an empty store. Grants deduplicate on (user, sub-app). Either
/// order of hosted-seed-then-fixture (or fixture alone) yields the same store.
/// </summary>
public static class SubAppTestSeed
{
    /// <summary>Makes the store contain the described sub-app row (by key).</summary>
    public static async Task<SubApplication> EnsureSubAppAsync(
        PortalDbContext db,
        string key,
        string name,
        string route,
        SubAppRole? defaultRole,
        bool enabled)
    {
        var app = await db.SubApplications.SingleOrDefaultAsync(a => a.Key == key);
        if (app is null)
        {
            app = new SubApplication
            {
                Key = key,
                Name = name,
                Route = route,
                DefaultRole = defaultRole,
                Enabled = enabled,
            };
            db.SubApplications.Add(app);
        }
        else
        {
            app.Name = name;
            app.Route = route;
            app.DefaultRole = defaultRole;
            app.Enabled = enabled;
        }

        await db.SaveChangesAsync();
        return app;
    }

    /// <summary>Makes the store contain one role grant (by user and sub-app).</summary>
    public static async Task EnsureRoleAsync(
        PortalDbContext db, string userSub, SubApplication subApp, SubAppRole role)
    {
        var exists = await db.UserSubAppRoles.AnyAsync(
            r => r.UserSub == userSub && r.SubApplicationId == subApp.Id);
        if (exists)
        {
            return;
        }

        db.UserSubAppRoles.Add(new UserSubAppRole
        {
            UserSub = userSub,
            SubApplicationId = subApp.Id,
            Role = role,
        });
        await db.SaveChangesAsync();
    }
}
