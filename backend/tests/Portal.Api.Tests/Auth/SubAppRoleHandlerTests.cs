using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Portal.Api.Auth;
using Portal.Core.Domain;
using Portal.Core.Permissions;

namespace Portal.Api.Tests.Auth;

/// <summary>
/// Unit tests for the per-sub-app role handler (design.md §6): effective
/// role vs. the requirement's minimum, the synthetic seed-admin grant from
/// config, and per-request memoization of resolver results. The resolver is
/// a hand-rolled fake — Moq 4.21 cannot back It.IsAnyType callbacks, and the
/// fake doubles as the call-count oracle for the memoization tests
/// (established pattern in this repo).
/// </summary>
public class SubAppRoleHandlerTests
{
    private const string SeedAdminsConfigKey = "Portal:SeedAdmins";

    [Fact]
    public async Task Admin_passes_a_viewer_requirement()
    {
        // Arrange — hierarchy: Admin implies every lower capability.
        var (handler, _) = CreateHandler(resolvedRole: SubAppRole.Admin);

        // Act
        var context = await EvaluateAsync(handler, User(sub: "user-1"), "weather", SubAppRole.Viewer);

        // Assert
        context.HasSucceeded.Should().BeTrue();
    }

    [Fact]
    public async Task Viewer_passes_a_viewer_requirement()
    {
        var (handler, _) = CreateHandler(resolvedRole: SubAppRole.Viewer);

        var context = await EvaluateAsync(handler, User(sub: "user-1"), "weather", SubAppRole.Viewer);

        context.HasSucceeded.Should().BeTrue();
    }

    [Fact]
    public async Task No_access_fails_the_requirement()
    {
        // Arrange — the resolver returned null: missing or disabled sub-app,
        // no explicit row, no default role.
        var (handler, resolver) = CreateHandler(resolvedRole: null);

        var context = await EvaluateAsync(handler, User(sub: "user-1"), "weather", SubAppRole.Viewer);

        context.HasSucceeded.Should().BeFalse();
        resolver.ResolveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Viewer_fails_a_contributor_requirement()
    {
        var (handler, _) = CreateHandler(resolvedRole: SubAppRole.Viewer);

        var context = await EvaluateAsync(handler, User(sub: "user-1"), "weather", SubAppRole.Contributor);

        context.HasSucceeded.Should().BeFalse();
    }

    [Fact]
    public async Task Seed_admin_listed_by_username_passes_without_touching_the_database()
    {
        // Arrange — the config lists a preferred_username while the roles
        // table stores GUID subs; the username match must grant access with
        // an empty database (that is the whole point of matching at policy
        // time instead of seeding rows at startup).
        var (handler, resolver) = CreateHandler(
            resolvedRole: null,
            seedAdmins: "portal-admin;weather-ops");

        var context = await EvaluateAsync(
            handler,
            User(sub: "sub-that-has-no-rows", preferredUsername: "weather-ops"),
            "weather",
            SubAppRole.Admin);

        context.HasSucceeded.Should().BeTrue();
        resolver.ResolveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Seed_admin_listed_by_sub_passes_without_touching_the_database()
    {
        var (handler, resolver) = CreateHandler(
            resolvedRole: null,
            seedAdmins: "11111111-1111-1111-1111-111111111111");

        var context = await EvaluateAsync(
            handler,
            User(sub: "11111111-1111-1111-1111-111111111111"),
            "weather",
            SubAppRole.Viewer);

        context.HasSucceeded.Should().BeTrue();
        resolver.ResolveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Seed_admin_match_is_exact_and_case_sensitive()
    {
        // Arrange — "exact match" per the config contract: different casing
        // is NOT a seed admin, so evaluation falls through to the normal
        // resolver path (which denies this user).
        var (handler, resolver) = CreateHandler(
            resolvedRole: null,
            seedAdmins: "Weather-Admin");

        var context = await EvaluateAsync(
            handler,
            User(sub: "user-1", preferredUsername: "weather-admin"),
            "weather",
            SubAppRole.Viewer);

        context.HasSucceeded.Should().BeFalse();
        resolver.ResolveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Blank_sub_claim_fails_without_crashing_or_querying()
    {
        // Arrange — a principal with no sub claim at all (and no seed-admin
        // match) must simply fail: no exception, no database call.
        var (handler, resolver) = CreateHandler(resolvedRole: SubAppRole.Admin);

        var context = await EvaluateAsync(
            handler,
            User(sub: null, preferredUsername: "someone-else"),
            "weather",
            SubAppRole.Viewer);

        context.HasSucceeded.Should().BeFalse();
        resolver.ResolveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Effective_role_is_resolved_once_per_user_and_sub_app_per_request()
    {
        // Arrange — one request (one HttpContext), two authorization
        // evaluations for the same (user, sub-app): the second must hit the
        // per-request memo, not the database.
        var (handler, resolver) = CreateHandler(resolvedRole: SubAppRole.Viewer);
        var http = new DefaultHttpContext();
        http.User = User(sub: "user-1");

        var first = await EvaluateAsync(handler, http, "weather", SubAppRole.Viewer);
        var second = await EvaluateAsync(handler, http, "weather", SubAppRole.Viewer);

        first.HasSucceeded.Should().BeTrue();
        second.HasSucceeded.Should().BeTrue();
        resolver.ResolveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Resolved_no_access_is_memoized_too()
    {
        // Arrange — a null result is a resolution outcome, not an absence:
        // re-evaluations must reuse it rather than re-query.
        var (handler, resolver) = CreateHandler(resolvedRole: null);
        var http = new DefaultHttpContext();
        http.User = User(sub: "user-1");

        var first = await EvaluateAsync(handler, http, "weather", SubAppRole.Viewer);
        var second = await EvaluateAsync(handler, http, "weather", SubAppRole.Viewer);

        first.HasSucceeded.Should().BeFalse();
        second.HasSucceeded.Should().BeFalse();
        resolver.ResolveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Different_sub_app_keys_are_resolved_separately()
    {
        // Arrange — memoization is scoped per (user, sub-app); a second
        // sub-app on the same request is its own resolution.
        var (handler, resolver) = CreateHandler(resolvedRole: SubAppRole.Viewer);
        var http = new DefaultHttpContext();
        http.User = User(sub: "user-1");

        await EvaluateAsync(handler, http, "weather", SubAppRole.Viewer);
        await EvaluateAsync(handler, http, "reports", SubAppRole.Viewer);

        resolver.ResolveCalls.Should().Be(2);
    }

    // -- the admin requirement (Task 7) --------------------------------------

    [Fact]
    public async Task Seed_admin_passes_the_admin_requirement_without_touching_the_database()
    {
        var (handler, resolver) = CreateHandler(
            resolvedRole: null,
            seedAdmins: "portal-admin");

        var context = await EvaluateAdminAsync(
            handler,
            User(sub: "any-user-sub", preferredUsername: "portal-admin"),
            routeKey: "weather");

        context.HasSucceeded.Should().BeTrue();
        resolver.ResolveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Effective_admin_passes_the_admin_requirement()
    {
        // Arrange — not a seed admin, but the resolver says Admin on the
        // sub-app named by the route value.
        var (handler, resolver) = CreateHandler(resolvedRole: SubAppRole.Admin);

        var context = await EvaluateAdminAsync(
            handler, User(sub: "user-1"), routeKey: "weather");

        context.HasSucceeded.Should().BeTrue();
        resolver.ResolveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Contributor_fails_the_admin_requirement()
    {
        var (handler, _) = CreateHandler(resolvedRole: SubAppRole.Contributor);

        var context = await EvaluateAdminAsync(
            handler, User(sub: "user-1"), routeKey: "weather");

        context.HasSucceeded.Should().BeFalse();
    }

    [Fact]
    public async Task No_access_fails_the_admin_requirement()
    {
        var (handler, resolver) = CreateHandler(resolvedRole: null);

        var context = await EvaluateAdminAsync(
            handler, User(sub: "user-1"), routeKey: "weather");

        context.HasSucceeded.Should().BeFalse();
        resolver.ResolveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Missing_route_value_fails_closed()
    {
        // Arrange — the requirement reads the sub-app key from the route
        // values; a route that does not carry it (a wiring bug) must deny
        // quietly, never resolve against a null key.
        var (handler, resolver) = CreateHandler(resolvedRole: SubAppRole.Admin);

        var context = await EvaluateAdminAsync(
            handler, User(sub: "user-1"), routeKey: null);

        context.HasSucceeded.Should().BeFalse();
        resolver.ResolveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Admin_requirement_shares_the_per_request_memo_with_the_role_requirement()
    {
        // Arrange — one request evaluates the same (user, sub-app) through
        // the role policy first and the admin policy second: the memoization
        // machinery is shared, so the database is hit exactly once. The
        // route value is planted on the SHARED context (the admin
        // requirement reads the key from the route at policy time).
        var (handler, resolver) = CreateHandler(resolvedRole: SubAppRole.Admin);
        var http = new DefaultHttpContext();
        http.User = User(sub: "user-1");
        http.Request.RouteValues[SubAppAdminRequirement.DefaultRouteValueName] = "weather";

        var roleOutcome = await EvaluateAsync(handler, http, "weather", SubAppRole.Viewer);
        var adminOutcome = await EvaluateAdminAsync(handler, http);

        roleOutcome.HasSucceeded.Should().BeTrue();
        adminOutcome.HasSucceeded.Should().BeTrue();
        resolver.ResolveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Blank_sub_claim_fails_the_admin_requirement()
    {
        var (handler, resolver) = CreateHandler(resolvedRole: SubAppRole.Admin);

        var context = await EvaluateAdminAsync(
            handler,
            User(sub: null, preferredUsername: "not-listed"),
            routeKey: "weather");

        context.HasSucceeded.Should().BeFalse();
        resolver.ResolveCalls.Should().Be(0);
    }

    private static (SubAppRoleHandler Handler, FakeRoleResolver Resolver) CreateHandler(
        SubAppRole? resolvedRole = null,
        string? seedAdmins = null)
    {
        var resolver = new FakeRoleResolver(resolvedRole);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SeedAdminsConfigKey] = seedAdmins,
            })
            .Build();
        return (new SubAppRoleHandler(resolver, new SeedAdminMatcher(configuration)), resolver);
    }

    private static ClaimsPrincipal User(string? sub, string? preferredUsername = null)
    {
        var claims = new List<Claim>();
        if (sub is not null)
        {
            claims.Add(new Claim("sub", sub));
        }

        if (preferredUsername is not null)
        {
            claims.Add(new Claim("preferred_username", preferredUsername));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static Task<AuthorizationHandlerContext> EvaluateAsync(
        SubAppRoleHandler handler,
        ClaimsPrincipal user,
        string subAppKey,
        SubAppRole minimumRole)
    {
        var http = new DefaultHttpContext();
        http.User = user;
        return EvaluateAsync(handler, http, subAppKey, minimumRole);
    }

    private static async Task<AuthorizationHandlerContext> EvaluateAsync(
        SubAppRoleHandler handler,
        HttpContext http,
        string subAppKey,
        SubAppRole minimumRole)
    {
        var requirement = new SubAppRoleRequirement(subAppKey, minimumRole);
        var context = new AuthorizationHandlerContext([requirement], http.User, http);
        await handler.HandleAsync(context);
        return context;
    }

    /// <summary>
    /// Evaluates the admin requirement (Task 7): <paramref name="routeKey"/>
    /// plants the route value the requirement reads the sub-app key from
    /// (null simulates a route without it).
    /// </summary>
    private static Task<AuthorizationHandlerContext> EvaluateAdminAsync(
        SubAppRoleHandler handler,
        ClaimsPrincipal user,
        string? routeKey)
    {
        var http = new DefaultHttpContext();
        http.User = user;
        if (routeKey is not null)
        {
            http.Request.RouteValues[SubAppAdminRequirement.DefaultRouteValueName] = routeKey;
        }

        return EvaluateAdminAsync(handler, http);
    }

    private static async Task<AuthorizationHandlerContext> EvaluateAdminAsync(
        SubAppRoleHandler handler,
        HttpContext http)
    {
        var requirement = new SubAppAdminRequirement();
        var context = new AuthorizationHandlerContext([requirement], http.User, http);
        await handler.HandleAsync(context);
        return context;
    }

    /// <summary>
    /// Hand-rolled <see cref="IRoleResolver"/> fake: returns one canned role
    /// for every resolution and counts calls (the memoization oracle).
    /// </summary>
    private sealed class FakeRoleResolver(SubAppRole? resolvedRole) : IRoleResolver
    {
        public int ResolveCalls { get; private set; }

        public Task<SubAppRole?> ResolveAsync(string userSub, string subAppKey, CancellationToken cancellationToken = default)
        {
            ResolveCalls++;
            return Task.FromResult(resolvedRole);
        }

        public Task<IReadOnlyDictionary<string, SubAppRole>> GetEffectiveRolesAsync(string userSub, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Not exercised by the role handler.");
    }
}

/// <summary>
/// The requirement and its attribute twin reject wiring bugs at construction
/// (blank sub-app key, None or out-of-range minimum role) — the same
/// loud-guard posture the resolver applies to blank inputs.
/// </summary>
public class SubAppRoleRequirementTests
{
    [Fact]
    public void Requirement_rejects_a_blank_sub_app_key()
    {
        var blankKey = () => new SubAppRoleRequirement("   ", SubAppRole.Viewer);
        blankKey.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Requirement_rejects_a_none_or_out_of_range_minimum_role()
    {
        var none = () => new SubAppRoleRequirement("weather", SubAppRole.None);
        var undefined = () => new SubAppRoleRequirement("weather", (SubAppRole)99);
        none.Should().Throw<ArgumentException>();
        undefined.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Attribute_carries_the_requirement_data_and_uses_the_same_guards()
    {
        var attribute = new RequireSubAppRoleAttribute("weather", SubAppRole.Contributor);
        attribute.SubAppKey.Should().Be("weather");
        attribute.MinimumRole.Should().Be(SubAppRole.Contributor);

        var blankKey = () => new RequireSubAppRoleAttribute(" ", SubAppRole.Viewer);
        blankKey.Should().Throw<ArgumentException>();
    }
}

/// <summary>
/// The admin requirement (Task 7): the route-value name defaults to
/// <c>key</c> — the segment every roles-management route names its sub-app
/// parameter with — and rejects a blank override at construction, the same
/// loud-guard posture as the role requirement.
/// </summary>
public class SubAppAdminRequirementTests
{
    [Fact]
    public void Requirement_defaults_to_the_key_route_value()
    {
        var requirement = new SubAppAdminRequirement();
        requirement.SubAppKeyRouteValue.Should().Be("key");
    }

    [Fact]
    public void Requirement_rejects_a_blank_route_value_name()
    {
        var blank = () => new SubAppAdminRequirement("   ");
        blank.Should().Throw<ArgumentException>();
    }
}
