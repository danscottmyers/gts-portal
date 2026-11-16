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
}
