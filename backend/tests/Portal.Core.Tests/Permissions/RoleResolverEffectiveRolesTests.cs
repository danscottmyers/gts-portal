using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Portal.Core.Data;
using Portal.Core.Domain;
using Portal.Core.Permissions;

namespace Portal.Core.Tests.Permissions;

/// <summary>
/// Unit tests for <see cref="IRoleResolver.GetEffectiveRolesAsync"/> — the
/// query behind <c>GET /api/v1/me</c> and the Home-screen bootstrap data
/// (design.md §6): every <em>enabled</em> sub-app the user holds ANY effective
/// role on, explicit rows winning over the sub-app's default role.
/// Runs against the EF Core InMemory provider like the resolver tests.
/// </summary>
public class RoleResolverEffectiveRolesTests
{
    private static SubApplication SubApp(
        string key,
        SubAppRole? defaultRole = null,
        bool enabled = true) =>
        new()
        {
            Id = key.GetHashCode(),
            Key = key,
            Name = key,
            Route = $"/{key}",
            DefaultRole = defaultRole,
            Enabled = enabled,
        };

    private static UserSubAppRole Role(string userSub, int subApplicationId, SubAppRole role) =>
        new()
        {
            UserSub = userSub,
            SubApplicationId = subApplicationId,
            Role = role,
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
    public async Task Explicit_rows_are_returned_for_enabled_sub_apps()
    {
        // Arrange — weather defaults everyone to Viewer; the user holds an
        // explicit Admin grant on it and an explicit Viewer grant on reports.
        var weather = SubApp("weather", defaultRole: SubAppRole.Viewer);
        var reports = SubApp("reports");
        using var db = CreateContext(
            weather,
            reports,
            Role("user-1", weather.Id, SubAppRole.Admin),
            Role("user-1", reports.Id, SubAppRole.Viewer));
        var resolver = new RoleResolver(db);

        // Act
        var roles = await resolver.GetEffectiveRolesAsync("user-1");

        // Assert
        roles.Should().BeEquivalentTo(new Dictionary<string, SubAppRole>
        {
            ["weather"] = SubAppRole.Admin,
            ["reports"] = SubAppRole.Viewer,
        });
    }

    [Fact]
    public async Task Default_role_is_included_without_explicit_rows()
    {
        // Arrange — the design's bootstrap case: weather grants Viewer to
        // every authenticated user via default_role, so /me must surface it
        // even when the user has zero explicit rows.
        using var db = CreateContext(SubApp("weather", defaultRole: SubAppRole.Viewer));
        var resolver = new RoleResolver(db);

        // Act
        var roles = await resolver.GetEffectiveRolesAsync("user-1");

        // Assert
        roles.Should().BeEquivalentTo(new Dictionary<string, SubAppRole>
        {
            ["weather"] = SubAppRole.Viewer,
        });
    }

    [Fact]
    public async Task Explicit_role_wins_over_the_default_role()
    {
        // Arrange — one sub-app, explicit Contributor beats default Viewer.
        var weather = SubApp("weather", defaultRole: SubAppRole.Viewer);
        using var db = CreateContext(weather, Role("user-1", weather.Id, SubAppRole.Contributor));
        var resolver = new RoleResolver(db);

        // Act
        var roles = await resolver.GetEffectiveRolesAsync("user-1");

        // Assert
        roles.Should().BeEquivalentTo(new Dictionary<string, SubAppRole>
        {
            ["weather"] = SubAppRole.Contributor,
        });
    }

    [Fact]
    public async Task Sub_apps_the_user_has_no_access_to_are_omitted()
    {
        // Arrange — enabled sub-app with no default and no grant for the user:
        // no access, so it must not appear in the dictionary at all.
        var weather = SubApp("weather", defaultRole: SubAppRole.Viewer);
        var classified = SubApp("classified");
        using var db = CreateContext(weather, classified);
        var resolver = new RoleResolver(db);

        // Act
        var roles = await resolver.GetEffectiveRolesAsync("user-1");

        // Assert
        roles.Keys.Should().BeEquivalentTo(["weather"]);
    }

    [Fact]
    public async Task Disabled_sub_apps_are_excluded_even_with_explicit_grants()
    {
        // Arrange — the disabled check wins over both the default role and an
        // explicit Admin row (mirrors ResolveAsync).
        var enabled = SubApp("weather", defaultRole: SubAppRole.Viewer);
        var disabled = SubApp("legacy", defaultRole: SubAppRole.Admin, enabled: false);
        using var db = CreateContext(
            enabled,
            disabled,
            Role("user-1", disabled.Id, SubAppRole.Admin));
        var resolver = new RoleResolver(db);

        // Act
        var roles = await resolver.GetEffectiveRolesAsync("user-1");

        // Assert
        roles.Keys.Should().BeEquivalentTo(["weather"]);
    }

    [Fact]
    public async Task Unknown_user_with_no_default_roles_gets_an_empty_result()
    {
        // Arrange — a user who never touched the portal against a registry
        // that grants nothing by default: an empty map, not an error.
        using var db = CreateContext(SubApp("classified"));
        var resolver = new RoleResolver(db);

        // Act
        var roles = await resolver.GetEffectiveRolesAsync("user-unknown");

        // Assert
        roles.Should().BeEmpty();
    }

    [Fact]
    public async Task Stored_none_rows_omit_the_sub_app_from_the_effective_map()
    {
        // Arrange — a stored SubAppRole.None row is bad seed data that must
        // never surface as a role. This resolver method is the SINGLE filter
        // choke point (Task 7): an explicit None row wins over the sub-app's
        // default (the same precedence ResolveAsync applies), and the result
        // is the app being OMITTED — not serialized as "none" and not
        // silently falling back to the default role.
        var weather = SubApp("weather", defaultRole: SubAppRole.Viewer);
        using var db = CreateContext(weather, Role("user-1", weather.Id, SubAppRole.None));
        var resolver = new RoleResolver(db);

        // Act
        var roles = await resolver.GetEffectiveRolesAsync("user-1");

        // Assert
        roles.Should().BeEmpty(
            "the explicit None row wins over the default and must omit the sub-app entirely");
    }

    [Fact]
    public async Task Blank_user_sub_throws_before_any_database_call()
    {
        // Arrange — same wiring-bug guard as ResolveAsync.
        using var db = CreateContext(SubApp("weather", defaultRole: SubAppRole.Viewer));
        var resolver = new RoleResolver(db);

        // Act
        var nullSub = () => resolver.GetEffectiveRolesAsync(null!);
        var blankSub = () => resolver.GetEffectiveRolesAsync("   ");

        // Assert
        await nullSub.Should().ThrowAsync<ArgumentException>();
        await blankSub.Should().ThrowAsync<ArgumentException>();
    }
}
