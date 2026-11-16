using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Portal.Core.Data;
using Portal.Core.Domain;
using Portal.Core.Permissions;

namespace Portal.Core.Tests.Permissions;

/// <summary>
/// Unit tests for the effective-role resolver — the security core of the
/// portal (design.md §6). Runs against the EF Core InMemory provider; these
/// tests exercise resolver logic, not schema.
/// </summary>
public class RoleResolverTests
{
    private static SubApplication Weather(SubAppRole? defaultRole = SubAppRole.Viewer) =>
        new()
        {
            Id = 1,
            Key = "weather",
            Name = "Weather",
            Route = "/weather",
            DefaultRole = defaultRole,
            Enabled = true,
        };

    private static PortalDbContext CreateContext(params object[] rows)
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var db = new PortalDbContext(options);
        db.AddRange(rows);
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task Highest_explicit_role_wins_over_default()
    {
        // Arrange
        var roleRow = new UserSubAppRole
        {
            UserSub = "user-1",
            SubApplicationId = 1,
            Role = SubAppRole.Admin,
        };
        using var db = CreateContext(Weather(), roleRow);
        var resolver = new RoleResolver(db);

        // Act
        var role = await resolver.ResolveAsync("user-1", "weather");

        // Assert
        role.Should().Be(SubAppRole.Admin);
    }

    [Fact]
    public async Task Highest_of_multiple_explicit_rows_wins()
    {
        // Arrange — two rows for the same (user, sub-app) pair violate the
        // unique index on Postgres (that check belongs to the integration
        // suite), but the resolver must still pick the highest rather than
        // rely on there being at most one row.
        var viewerRow = new UserSubAppRole
        {
            UserSub = "user-1",
            SubApplicationId = 1,
            Role = SubAppRole.Viewer,
        };
        var adminRow = new UserSubAppRole
        {
            UserSub = "user-1",
            SubApplicationId = 1,
            Role = SubAppRole.Admin,
        };
        using var db = CreateContext(Weather(), viewerRow, adminRow);
        var resolver = new RoleResolver(db);

        // Act
        var role = await resolver.ResolveAsync("user-1", "weather");

        // Assert
        role.Should().Be(SubAppRole.Admin);
    }

    [Fact]
    public async Task Roles_are_isolated_per_user()
    {
        // Arrange — user-1 holds an explicit Admin grant; user-2 has no row
        // and must fall back to the sub-app's default role, not inherit
        // user-1's grant.
        var adminRow = new UserSubAppRole
        {
            UserSub = "user-1",
            SubApplicationId = 1,
            Role = SubAppRole.Admin,
        };
        using var db = CreateContext(Weather(), adminRow);
        var resolver = new RoleResolver(db);

        // Act
        var role = await resolver.ResolveAsync("user-2", "weather");

        // Assert
        role.Should().Be(SubAppRole.Viewer);
    }

    [Fact]
    public async Task Default_role_applies_when_no_row()
    {
        // Arrange — registry row only, no explicit grant for user-1.
        using var db = CreateContext(Weather());
        var resolver = new RoleResolver(db);

        // Act
        var role = await resolver.ResolveAsync("user-1", "weather");

        // Assert
        role.Should().Be(SubAppRole.Viewer);
    }

    [Fact]
    public async Task No_row_and_no_default_means_no_access()
    {
        // Arrange — enabled sub-app, no DefaultRole, no explicit row:
        // the resolver's fallback (DefaultRole) is null, i.e. no access.
        using var db = CreateContext(Weather(defaultRole: null));
        var resolver = new RoleResolver(db);

        // Act
        var role = await resolver.ResolveAsync("user-1", "weather");

        // Assert
        role.Should().BeNull();
    }

    [Fact]
    public async Task Disabled_sub_app_means_no_access()
    {
        // Arrange — user holds an explicit Admin row and the sub-app has a
        // Viewer default, but the disabled check must win regardless.
        var weather = Weather();
        weather.Enabled = false;
        var roleRow = new UserSubAppRole
        {
            UserSub = "user-1",
            SubApplicationId = 1,
            Role = SubAppRole.Admin,
        };
        using var db = CreateContext(weather, roleRow);
        var resolver = new RoleResolver(db);

        // Act
        var role = await resolver.ResolveAsync("user-1", "weather");

        // Assert
        role.Should().BeNull();
    }

    [Fact]
    public void Admin_implies_contributor_implies_viewer()
    {
        // Assert — hierarchy per design.md §6: Admin ⊃ Contributor ⊃ Viewer.
        SubAppRole.Admin.CanView().Should().BeTrue();
        SubAppRole.Admin.CanContribute().Should().BeTrue();
        SubAppRole.Admin.CanAdminister().Should().BeTrue();

        SubAppRole.Contributor.CanView().Should().BeTrue();
        SubAppRole.Contributor.CanContribute().Should().BeTrue();
        SubAppRole.Contributor.CanAdminister().Should().BeFalse();

        SubAppRole.Viewer.CanView().Should().BeTrue();
        SubAppRole.Viewer.CanContribute().Should().BeFalse();
        SubAppRole.Viewer.CanAdminister().Should().BeFalse();

        SubAppRole.None.CanView().Should().BeFalse();
        SubAppRole.None.CanContribute().Should().BeFalse();
        SubAppRole.None.CanAdminister().Should().BeFalse();
    }

    [Fact]
    public async Task Unknown_sub_app_key_means_no_access()
    {
        // Arrange — no registry row for the requested key.
        using var db = CreateContext(Weather());
        var resolver = new RoleResolver(db);

        // Act
        var role = await resolver.ResolveAsync("user-1", "no-such-app");

        // Assert
        role.Should().BeNull();
    }

    [Fact]
    public async Task Blank_caller_input_throws_before_any_database_call()
    {
        // Arrange — an empty context: if the guard were missing, the resolver
        // would reach the database and silently return null (no access)
        // instead of throwing on the wiring bug.
        using var db = CreateContext();
        var resolver = new RoleResolver(db);

        // Act
        var nullSub = () => resolver.ResolveAsync(null!, "weather");
        var blankSub = () => resolver.ResolveAsync("   ", "weather");
        var nullKey = () => resolver.ResolveAsync("user-1", null!);
        var emptyKey = () => resolver.ResolveAsync("user-1", "");

        // Assert
        await nullSub.Should().ThrowAsync<ArgumentException>();
        await blankSub.Should().ThrowAsync<ArgumentException>();
        await nullKey.Should().ThrowAsync<ArgumentException>();
        await emptyKey.Should().ThrowAsync<ArgumentException>();
    }
}
