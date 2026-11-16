using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Portal.Api.Auth;
using Portal.Api.Tests.Middleware;

namespace Portal.Api.Tests.Auth;

/// <summary>
/// The JwtBearer event set contract: a challenge becomes the 401
/// AUTH_UNAUTHENTICATED envelope, a forbidden outcome the 403
/// AUTH_PERMISSION_DENIED envelope — both with the standard's safe customer
/// messages and populated meta. Driven through the REAL event delegates over
/// a DefaultHttpContext, exactly the contexts the bearer handler constructs.
/// </summary>
public class AuthenticationEnvelopeEventsTests
{
    [Fact]
    public async Task Challenge_event_writes_the_401_envelope_and_suppresses_the_default_challenge()
    {
        // Arrange
        var events = AuthenticationEnvelopeEvents.Create();
        var (context, body) = Capture();
        var challenge = new JwtBearerChallengeContext(
            context,
            new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
            new JwtBearerOptions(),
            new AuthenticationProperties());

        // Act
        await events.OnChallenge!(challenge);

        // Assert — the envelope replaces the framework's bare challenge.
        challenge.Handled.Should().BeTrue();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);

        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("AUTH_UNAUTHENTICATED");
        error.GetProperty("message").GetString().Should().Be("Please check your login credentials and try again.");
        error.TryGetProperty("details", out _).Should().BeFalse();

        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(EnvelopeTests.TimestampPattern);
    }

    [Fact]
    public async Task Forbidden_event_writes_the_403_envelope()
    {
        // Arrange
        var events = AuthenticationEnvelopeEvents.Create();
        var (context, body) = Capture();
        var forbidden = new ForbiddenContext(
            context,
            new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
            new JwtBearerOptions());

        // Act
        await events.OnForbidden!(forbidden);

        // Assert
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("AUTH_PERMISSION_DENIED");
        error.GetProperty("message").GetString().Should().Be("You don't have permission to access this.");
    }

    [Fact]
    public async Task Challenge_event_after_the_response_started_leaves_the_framework_challenge_intact()
    {
        // Arrange — headers are already on the wire: an envelope cannot be
        // written and setting StatusCode would throw, so the guard must NOT
        // mark the challenge handled (the framework default proceeds).
        var events = AuthenticationEnvelopeEvents.Create();
        var (context, body) = Capture();
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        var challenge = new JwtBearerChallengeContext(
            context,
            new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
            new JwtBearerOptions(),
            new AuthenticationProperties());

        // Act
        await events.OnChallenge!(challenge);

        // Assert
        challenge.Handled.Should().BeFalse();
        body.Length.Should().Be(0);
    }

    [Fact]
    public async Task Forbidden_event_after_the_response_started_writes_nothing()
    {
        // Arrange
        var events = AuthenticationEnvelopeEvents.Create();
        var (context, body) = Capture();
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        var forbidden = new ForbiddenContext(
            context,
            new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
            new JwtBearerOptions());

        // Act
        await events.OnForbidden!(forbidden);

        // Assert — nothing was attempted, nothing was written.
        body.Length.Should().Be(0);
    }

    private static (HttpContext Context, MemoryStream Body) Capture()
    {
        var body = new MemoryStream();
        var context = new DefaultHttpContext { Response = { Body = body } };
        return (context, body);
    }
}

/// <summary>
/// Integration tests over the real pipeline (no Docker): an anonymous call
/// to a protected endpoint is answered by the 401 envelope — the DbContext
/// stays configured-but-never-connected on this path — the version header
/// rides on every /api response, unmatched routes keep their plain 404, and
/// a rejected bearer token proves the suppression on the actual wire.
/// </summary>
public class AuthenticationChallengeIntegrationTests
{
    [Fact]
    public async Task Unauthenticated_call_to_a_protected_endpoint_returns_the_401_envelope()
    {
        // Arrange — the anonymous factory keeps Program's Postgres-backed
        // DbContext registration intact; reaching this assertion proves the
        // challenge path never needed it.
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/v1/me");

        // Assert — status, envelope body, and the version header.
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues(ApiVersionMiddlewareHeader()).Should().ContainSingle().Which.Should().Be("v1");
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("AUTH_UNAUTHENTICATED");
        error.GetProperty("message").GetString().Should().Be("Please check your login credentials and try again.");
        error.TryGetProperty("details", out _).Should().BeFalse();

        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(EnvelopeTests.TimestampPattern);
    }

    [Fact]
    public async Task Garbage_bearer_token_returns_the_401_envelope_with_no_www_authenticate_on_the_wire()
    {
        // Arrange — a syntactically present but unverifiable token: the
        // handler tries to fetch realm metadata from the (absent) local
        // Keycloak, validation fails, and the challenge path runs. This is
        // the real proof that OnChallenge suppresses the framework's bare
        // 401 — the WWW-Authenticate error details never reach the wire.
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer not-a-real-token");

        // Act
        var response = await client.GetAsync("/api/v1/me");

        // Assert — envelope shape, and NO WWW-Authenticate header at all.
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.Contains("WWW-Authenticate").Should().BeFalse(
            "the challenge must be fully suppressed; its error details would leak token-validation internals");
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("AUTH_UNAUTHENTICATED");
        error.GetProperty("message").GetString().Should().Be("Please check your login credentials and try again.");

        response.Headers.GetValues(ApiVersionMiddlewareHeader()).Should().ContainSingle().Which.Should().Be("v1");
    }

    [Fact]
    public async Task Unmatched_api_route_stays_a_plain_404_but_carries_the_version_header()
    {
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/does-not-exist");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.GetValues(ApiVersionMiddlewareHeader()).Should().ContainSingle().Which.Should().Be("v1");
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Non_api_routes_carry_no_version_header()
    {
        await using var factory = new AnonymousPortalApiFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.Contains(ApiVersionMiddlewareHeader()).Should().BeFalse();
    }

    private static string ApiVersionMiddlewareHeader() => "API-Version";
}

/// <summary>
/// The <c>GET /api/v1/me</c> success smoke, authenticated through the
/// header-driven test scheme against the InMemory-seeded registry: explicit
/// grants win over defaults, defaults grant every authenticated user,
/// disabled sub-apps never appear, stored None rows are filtered, and the
/// synthetic seed-admin grant surfaces as <c>isPortalAdmin</c> (no Docker
/// involved). The registry is seeded by <see cref="AuthenticatedPortalApiFactory"/>
/// itself.
/// </summary>
public class MeEndpointTests : IClassFixture<AuthenticatedPortalApiFactory>
{
    private readonly AuthenticatedPortalApiFactory _factory;

    public MeEndpointTests(AuthenticatedPortalApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Authenticated_user_gets_identity_and_default_role_access()
    {
        // Arrange — spa-user has no explicit rows; weather's default role
        // grants Viewer to every authenticated user.
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "spa-user");
        client.DefaultRequestHeaders.Add(TestAuthHandler.UsernameHeader, "spa.user");

        // Act
        var response = await client.GetAsync("/api/v1/me");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("sub").GetString().Should().Be("spa-user");
        data.GetProperty("preferredUsername").GetString().Should().Be("spa.user");
        data.GetProperty("isPortalAdmin").GetBoolean().Should().BeFalse();

        data.GetProperty("roles").EnumerateArray()
            .Select(r => (Key: r.GetProperty("subAppKey").GetString(), Role: r.GetProperty("role").GetString()))
            .Should().Equal([("weather", "viewer")]);

        document.RootElement.GetProperty("meta").GetProperty("version").GetString().Should().Be("v1");
    }

    [Fact]
    public async Task Seed_admin_matched_by_sub_is_surfaced_as_portal_admin_with_db_roles()
    {
        // Arrange — the synthetic global-admin grant lives only in config;
        // /me must surface it so the SPA's PermissionGuard does not lock the
        // bootstrap admin out. DB roles still flow normally (weather's
        // default applies to everyone, seed admin or not).
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "00000000-0000-0000-0000-000000000123");

        // Act
        var response = await client.GetAsync("/api/v1/me");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("sub").GetString().Should().Be("00000000-0000-0000-0000-000000000123");
        data.GetProperty("isPortalAdmin").GetBoolean().Should().BeTrue();

        data.GetProperty("roles").EnumerateArray()
            .Select(r => (Key: r.GetProperty("subAppKey").GetString(), Role: r.GetProperty("role").GetString()))
            .Should().Equal([(AuthenticatedPortalApiFactory.WeatherKey, "viewer")]);
    }

    [Fact]
    public async Task Seed_admin_matched_by_username_is_surfaced_as_portal_admin()
    {
        // Arrange — the config lists this preferred_username while the sub
        // is unlisted (and the DB has no rows for either): the username
        // match alone must flip the flag.
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "just-a-user");
        client.DefaultRequestHeaders.Add(TestAuthHandler.UsernameHeader, "seed-username");

        // Act
        var response = await client.GetAsync("/api/v1/me");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("data")
            .GetProperty("isPortalAdmin").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Stored_none_role_is_omitted_from_me_roles()
    {
        // Arrange — a stored SubAppRole.None row is bad seed data: /me must
        // not surface it as "role": "none". none-holder holds one such row
        // on the enabled no-default app "broken"; weather's default still
        // applies, so the only visible role is weather:viewer.
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "none-holder");

        // Act
        var response = await client.GetAsync("/api/v1/me");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("isPortalAdmin").GetBoolean().Should().BeFalse();

        data.GetProperty("roles").EnumerateArray()
            .Select(r => (Key: r.GetProperty("subAppKey").GetString(), Role: r.GetProperty("role").GetString()))
            .Should().Equal([("weather", "viewer")],
                "the stored None row on 'broken' must be filtered out, not serialized as 'none'");
    }

    [Fact]
    public async Task Explicit_grants_win_over_defaults_and_disabled_apps_are_hidden()
    {
        // Arrange — explicit-admin holds an Admin row on reports (which has
        // no default), while legacy is disabled and must never appear.
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "explicit-admin");

        // Act
        var response = await client.GetAsync("/api/v1/me");

        // Assert — roles sorted by sub-app key, deterministic wire order.
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("sub").GetString().Should().Be("explicit-admin");
        data.GetProperty("isPortalAdmin").GetBoolean().Should().BeFalse();

        data.GetProperty("roles").EnumerateArray()
            .Select(r => (Key: r.GetProperty("subAppKey").GetString(), Role: r.GetProperty("role").GetString()))
            .Should().Equal([(AuthenticatedPortalApiFactory.ReportsKey, "admin"), (AuthenticatedPortalApiFactory.WeatherKey, "viewer")]);
    }

    [Fact]
    public async Task Meta_and_headers_follow_the_envelope_contract_on_success()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "meta-checker");

        var response = await client.GetAsync("/api/v1/me");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(EnvelopeTests.TimestampPattern);
        meta.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
    }
}
