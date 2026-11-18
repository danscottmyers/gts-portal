using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Portal.Api.Tests.Auth;
using Portal.Api.Tests.Middleware;
using Portal.Core.Data;
using Portal.Core.Domain;

namespace Portal.Api.Tests.Integration;

/// <summary>
/// <c>GET /api/v1/subapps</c> over the real pipeline (no Docker): the Home
/// screen's bootstrap listing — enabled sub-apps the caller has ANY effective
/// role on (explicit grant or default role), each with its effective
/// <c>myRole</c> in the lowercase wire vocabulary; portal admins see every
/// enabled sub-app and the <c>isPortalAdmin</c> flag. Stored None rows never
/// surface, disabled sub-apps never surface, results are ordered by key.
/// </summary>
public class SubAppsEndpointTests
{
    [Fact]
    public async Task Regular_user_sees_enabled_sub_apps_granted_by_default_role()
    {
        // Arrange — spa-user holds no explicit rows; weather's default role
        // grants Viewer to every authenticated user. reports/broken have no
        // default and no grant, legacy is disabled.
        using var factory = await NewFactoryAsync();
        var client = Client(factory, sub: "spa-user");

        // Act
        var response = await client.GetAsync("/api/v1/subapps");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        using var body = await ParseAsync(response);
        var data = body.RootElement.GetProperty("data");
        data.GetProperty("isPortalAdmin").GetBoolean().Should().BeFalse();

        data.GetProperty("subApps").EnumerateArray()
            .Select(app => (Key: app.GetProperty("key").GetString(), MyRole: app.GetProperty("myRole").GetString()))
            .Should().Equal([("weather", "viewer")],
                "the default-role grant is the only access this user has");

        var weather = data.GetProperty("subApps")[0];
        weather.GetProperty("name").GetString().Should().Be("Weather");
        weather.GetProperty("route").GetString().Should().Be("/weather");
        weather.GetProperty("icon").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Explicit_grants_win_over_defaults_and_results_are_ordered_by_key()
    {
        // Arrange — explicit-admin holds an Admin row on reports (no default)
        // and gets weather:viewer from the default; the list must be ordered
        // reports, weather by key.
        using var factory = await NewFactoryAsync();
        var client = Client(factory, sub: "explicit-admin");

        var response = await client.GetAsync("/api/v1/subapps");

        using var body = await ParseAsync(response);
        var data = body.RootElement.GetProperty("data");
        data.GetProperty("subApps").EnumerateArray()
            .Select(app => (Key: app.GetProperty("key").GetString(), MyRole: app.GetProperty("myRole").GetString()))
            .Should().Equal([("reports", "admin"), ("weather", "viewer")]);
    }

    [Fact]
    public async Task Disabled_sub_apps_are_never_listed_even_with_explicit_grants()
    {
        // Arrange — legacy-admin holds an explicit Admin row on the DISABLED
        // legacy sub-app: the disabled check wins, so legacy never appears —
        // while weather (the default-role grant every authenticated user
        // holds) still does.
        using var factory = await NewFactoryAsync();
        var client = Client(factory, sub: "legacy-admin");

        var response = await client.GetAsync("/api/v1/subapps");

        using var body = await ParseAsync(response);
        body.RootElement.GetProperty("data").GetProperty("subApps").EnumerateArray()
            .Select(app => app.GetProperty("key").GetString())
            .Should().Equal(["weather"], "the disabled legacy app is excluded despite its Admin row");
    }

    [Fact]
    public async Task Stored_none_row_omits_the_sub_app_instead_of_granting_the_default()
    {
        // Arrange — none-on-weather holds an explicit None row on weather,
        // which HAS a default role. The explicit row wins (the same
        // precedence the effective-role resolver applies), and None must not
        // surface: the app is omitted entirely — not listed as "none" and
        // not silently re-granted through the default.
        using var factory = await NewFactoryAsync();
        var client = Client(factory, sub: "none-on-weather");

        var response = await client.GetAsync("/api/v1/subapps");

        using var body = await ParseAsync(response);
        body.RootElement.GetProperty("data").GetProperty("subApps")
            .EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async Task Portal_admin_sees_all_enabled_sub_apps_with_the_flag_set()
    {
        // Arrange — the synthetic config-declared grant makes this user a
        // portal admin: they administer the whole portal, so EVERY enabled
        // sub-app is listed; myRole stays their real resolved effective role
        // (weather's default applies; reports/broken grant them nothing →
        // null). The disabled legacy app is still hidden. Home filtering is
        // myRole != null || isPortalAdmin — the flag is why a portal admin
        // with a null myRole still sees the cards.
        using var factory = await NewFactoryAsync();
        var client = Client(factory, sub: AdminSub);

        var response = await client.GetAsync("/api/v1/subapps");

        using var body = await ParseAsync(response);
        var data = body.RootElement.GetProperty("data");
        data.GetProperty("isPortalAdmin").GetBoolean().Should().BeTrue();

        data.GetProperty("subApps").EnumerateArray()
            .Select(app => (
                Key: app.GetProperty("key").GetString(),
                MyRole: app.GetProperty("myRole").GetString(),
                RoleKind: app.GetProperty("myRole").ValueKind))
            .Should().Equal([
                ("broken", null, JsonValueKind.Null),
                ("reports", null, JsonValueKind.Null),
                ("weather", "viewer", JsonValueKind.String),
            ]);
    }

    [Fact]
    public async Task Portal_admin_matched_by_username_gets_the_flag_too()
    {
        // Arrange — the config lists this preferred_username; the sub is
        // unlisted and the DB has no rows for either identifier.
        using var factory = await NewFactoryAsync();
        var client = Client(factory, sub: "just-a-user", username: "seed-username");

        var response = await client.GetAsync("/api/v1/subapps");

        using var body = await ParseAsync(response);
        var data = body.RootElement.GetProperty("data");
        data.GetProperty("isPortalAdmin").GetBoolean().Should().BeTrue();
        data.GetProperty("subApps").EnumerateArray()
            .Select(app => app.GetProperty("key").GetString())
            .Should().Equal(["broken", "reports", "weather"],
                "the portal admin sees every enabled sub-app regardless of grants");
    }

    [Fact]
    public async Task Unauthenticated_call_gets_the_401_envelope()
    {
        using var factory = await NewFactoryAsync();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/subapps");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");
        await AssertErrorAsync(response, "AUTH_UNAUTHENTICATED",
            "Please check your login credentials and try again.");
    }

    // -- constants ---------------------------------------------------------

    /// <summary>The test realm's seed admin, listed by sub in the factory config.</summary>
    public const string AdminSub = "00000000-0000-0000-0000-000000000123";

    // -- helpers -----------------------------------------------------------

    internal static async Task<JsonDocument> ParseAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(raw);
    }

    internal static HttpClient Client(SubAppsPortalApiFactory factory, string sub, string? username = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, sub);
        if (username is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.UsernameHeader, username);
        }

        return client;
    }

    internal static async Task<SubAppsPortalApiFactory> NewFactoryAsync()
    {
        var factory = new SubAppsPortalApiFactory();
        await factory.InitializeAsync();
        return factory;
    }

    internal static async Task AssertErrorAsync(
        HttpResponseMessage response, string expectedCode, string expectedMessage)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be(expectedCode);
        error.GetProperty("message").GetString().Should().Be(expectedMessage);

        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(EnvelopeTests.TimestampPattern);
    }
}

/// <summary>
/// The portal-admin role management endpoints,
/// <c>GET/PUT/DELETE /api/v1/subapps/{key}/roles</c>, over the real pipeline:
/// admin-gated by the route-key policy (seed admin OR effective admin of that
/// sub-app), the listing ordered role-desc then user-sub, PUT upserting with
/// an audit row, DELETE idempotent with an audit row, every failure in the
/// envelope.
/// </summary>
public class SubAppRolesEndpointTests
{
    [Fact]
    public async Task Admin_lists_assignments_ordered_by_role_desc_then_user_sub()
    {
        // Arrange — weather carries admin-a/admin-b (Admin) and viewer-v
        // (Viewer); the stored None row must be filtered out, never rendered
        // in the wire role vocabulary.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await client.GetAsync("/api/v1/subapps/weather/roles");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");

        using var body = await SubAppsEndpointTests.ParseAsync(response);
        body.RootElement.GetProperty("data").EnumerateArray()
            .Select(row => (UserSub: row.GetProperty("userSub").GetString(), Role: row.GetProperty("role").GetString()))
            .Should().Equal([("admin-a", "admin"), ("admin-b", "admin"), ("viewer-v", "viewer")],
                "role descending first (Admin before Viewer), user-sub ascending within a role; the None row is filtered");

        var meta = body.RootElement.GetProperty("meta");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Sub_app_admin_can_list_their_own_sub_apps_assignments()
    {
        // Arrange — explicit-admin is NOT a portal admin but IS the admin of
        // reports: the policy's effective-admin branch must let them list it.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: "explicit-admin");

        var response = await client.GetAsync("/api/v1/subapps/reports/roles");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await SubAppsEndpointTests.ParseAsync(response);
        body.RootElement.GetProperty("data").EnumerateArray()
            .Select(row => (UserSub: row.GetProperty("userSub").GetString(), Role: row.GetProperty("role").GetString()))
            .Should().Equal([("explicit-admin", "admin")]);
    }

    [Fact]
    public async Task Regular_viewer_gets_the_403_envelope()
    {
        // Arrange — weather-user is a weather viewer via the default role:
        // not a portal admin, not a weather admin.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: "weather-user");

        var response = await client.GetAsync("/api/v1/subapps/weather/roles");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");
        await SubAppsEndpointTests.AssertErrorAsync(response, "AUTH_PERMISSION_DENIED",
            "You don't have permission to access this.");
    }

    [Fact]
    public async Task Unauthenticated_call_gets_the_401_envelope()
    {
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/subapps/weather/roles");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");
        await SubAppsEndpointTests.AssertErrorAsync(response, "AUTH_UNAUTHENTICATED",
            "Please check your login credentials and try again.");
    }

    [Fact]
    public async Task Unknown_sub_app_key_on_get_gets_the_404_envelope()
    {
        // Arrange — the seed admin passes the policy, so the unknown key
        // surfaces as the endpoint's 404 rather than a 403.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await client.GetAsync("/api/v1/subapps/nope/roles");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");
        await SubAppsEndpointTests.AssertErrorAsync(response, "SUB_APP_NOT_FOUND",
            "The requested sub-app does not exist.");
    }

    // -- PUT -----------------------------------------------------------------

    [Fact]
    public async Task Grant_creates_the_row_and_writes_the_audit_entry()
    {
        // Arrange — the target user has no rows at all.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        // Act
        var response = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": "new-contributor", "role": "contributor" }""");

        // Assert — the envelope carries the upserted assignment.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await SubAppsEndpointTests.ParseAsync(response);
        var data = body.RootElement.GetProperty("data");
        data.GetProperty("userSub").GetString().Should().Be("new-contributor");
        data.GetProperty("role").GetString().Should().Be("contributor");

        await WithDbAsync(factory, async db =>
        {
            var app = await db.SubApplications.SingleAsync(a => a.Key == "weather");
            var grant = await db.UserSubAppRoles.SingleAsync(
                r => r.UserSub == "new-contributor" && r.SubApplicationId == app.Id);
            grant.Role.Should().Be(SubAppRole.Contributor);

            // The audit row captures the ACTING admin, not the target user.
            var audit = await db.AuditLogEntries.SingleAsync();
            audit.ActorSub.Should().Be(SubAppsEndpointTests.AdminSub);
            audit.Action.Should().Be("role.granted");
            audit.Target.Should().Be("weather:new-contributor");
            audit.Detail.Should().Be("""{"role":"contributor"}""");
            audit.OccurredAt.Should().Be(factory.Clock.UtcNow);
        });
    }

    [Fact]
    public async Task Update_changes_the_role_and_writes_the_audit_entry()
    {
        // Arrange — explicit-admin already holds an Admin row on reports.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await PutAsync(client, "/api/v1/subapps/reports/roles",
            """{ "userSub": "explicit-admin", "role": "contributor" }""");

        // Assert — upsert, not duplicate: the row was UPDATED in place.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await WithDbAsync(factory, async db =>
        {
            var app = await db.SubApplications.SingleAsync(a => a.Key == "reports");
            var grants = await db.UserSubAppRoles
                .Where(r => r.UserSub == "explicit-admin" && r.SubApplicationId == app.Id)
                .ToListAsync();
            grants.Should().ContainSingle().Which.Role.Should().Be(SubAppRole.Contributor);

            var audit = await db.AuditLogEntries.SingleAsync();
            audit.Action.Should().Be("role.granted");
            audit.Target.Should().Be("reports:explicit-admin");
            audit.Detail.Should().Be("""{"role":"contributor"}""");
        });
    }

    [Fact]
    public async Task Role_string_parsing_is_case_insensitive()
    {
        // Arrange — the wire vocabulary is lowercase; lenient parsing keeps
        // hand-written clients honest while the response stays canonical.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": "upper-case-user", "role": "ADMIN" }""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await SubAppsEndpointTests.ParseAsync(response);
        body.RootElement.GetProperty("data").GetProperty("role").GetString().Should().Be("admin");
    }

    [Fact]
    public async Task Invalid_role_string_gets_the_400_envelope_and_writes_nothing()
    {
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": "someone", "role": "superuser" }""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");
        error.GetProperty("details").EnumerateArray()
            .Should().Contain(entry => entry.GetProperty("field").GetString() == "role");

        await WithDbAsync(factory, db =>
        {
            db.UserSubAppRoles.Should().NotContain(
                r => r.UserSub == "someone", "validation runs before any write");
            db.AuditLogEntries.Should().BeEmpty();
        });
    }

    [Fact]
    public async Task Blank_user_sub_gets_the_400_envelope()
    {
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var blank = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": "", "role": "viewer" }""");
        var whitespace = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": "   ", "role": "viewer" }""");

        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        whitespace.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var raw = await blank.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        document.RootElement.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("VALIDATION_ERROR");

        await WithDbAsync(factory, db => db.AuditLogEntries.Should().BeEmpty());
    }

    [Fact]
    public async Task Unknown_sub_app_key_on_put_gets_the_404_envelope()
    {
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await PutAsync(client, "/api/v1/subapps/nope/roles",
            """{ "userSub": "someone", "role": "viewer" }""");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await SubAppsEndpointTests.AssertErrorAsync(response, "SUB_APP_NOT_FOUND",
            "The requested sub-app does not exist.");
    }

    [Fact]
    public async Task Non_admin_put_gets_the_403_envelope_and_writes_nothing()
    {
        // Arrange — weather-user is a weather viewer, not an admin anywhere.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: "weather-user");

        var response = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": "self-promotion", "role": "admin" }""");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await SubAppsEndpointTests.AssertErrorAsync(response, "AUTH_PERMISSION_DENIED",
            "You don't have permission to access this.");

        await WithDbAsync(factory, db =>
        {
            db.UserSubAppRoles.Should().NotContain(r => r.UserSub == "self-promotion");
            db.AuditLogEntries.Should().BeEmpty("a denied call never writes an audit row");
        });
    }

    // -- DELETE ---------------------------------------------------------------

    [Fact]
    public async Task Delete_removes_the_grant_and_writes_the_audit_entry()
    {
        // Arrange — viewer-v holds an explicit Viewer row on weather.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await client.DeleteAsync("/api/v1/subapps/weather/roles/viewer-v");

        // Assert — the grant row is gone and the revocation is audited with
        // the ACTING admin as the actor.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await WithDbAsync(factory, async db =>
        {
            var app = await db.SubApplications.SingleAsync(a => a.Key == "weather");
            (await db.UserSubAppRoles.CountAsync(
                r => r.UserSub == "viewer-v" && r.SubApplicationId == app.Id))
                .Should().Be(0);

            var audit = await db.AuditLogEntries.SingleAsync();
            audit.ActorSub.Should().Be(SubAppsEndpointTests.AdminSub);
            audit.Action.Should().Be("role.revoked");
            audit.Target.Should().Be("weather:viewer-v");
            audit.Detail.Should().Be("""{"role":"viewer"}""");
            audit.OccurredAt.Should().Be(factory.Clock.UtcNow);
        });
    }

    [Fact]
    public async Task Second_delete_is_an_idempotent_success()
    {
        // Arrange — deleting an already-removed grant changes nothing: the
        // success envelope with a null data payload is the pinned contract,
        // and no second audit row is written (nothing changed).
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var first = await client.DeleteAsync("/api/v1/subapps/weather/roles/viewer-v");
        var second = await client.DeleteAsync("/api/v1/subapps/weather/roles/viewer-v");

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await SubAppsEndpointTests.ParseAsync(second);
        body.RootElement.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);
        body.RootElement.GetProperty("meta").GetProperty("version").GetString().Should().Be("v1");

        await WithDbAsync(factory, db =>
        {
            // Exactly one revocation actually happened; the no-op adds no
            // audit row.
            db.AuditLogEntries.Count(a => a.Action == "role.revoked").Should().Be(1);
        });
    }

    [Fact]
    public async Task Unknown_sub_app_key_on_delete_gets_the_404_envelope()
    {
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await client.DeleteAsync("/api/v1/subapps/nope/roles/someone");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await SubAppsEndpointTests.AssertErrorAsync(response, "SUB_APP_NOT_FOUND",
            "The requested sub-app does not exist.");
    }

    [Fact]
    public async Task Non_admin_delete_gets_the_403_envelope_and_changes_nothing()
    {
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: "weather-user");

        var response = await client.DeleteAsync("/api/v1/subapps/weather/roles/viewer-v");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await WithDbAsync(factory, db =>
        {
            db.UserSubAppRoles.Should().Contain(r => r.UserSub == "viewer-v",
                "a denied call removes nothing");
            db.AuditLogEntries.Should().BeEmpty();
        });
    }

    // -- request body (read explicitly, never a 500) -------------------------

    [Fact]
    public async Task Malformed_json_body_gets_the_400_envelope()
    {
        // Arrange — the seed admin passes the policy so the body parse is
        // actually reached.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        // Act — syntactically broken JSON, an empty body, and a literal null
        // are all "not the expected shape".
        var notJson = await PutAsync(client, "/api/v1/subapps/weather/roles", "{ not json");
        var empty = await PutAsync(client, "/api/v1/subapps/weather/roles", "");
        var literalNull = await PutAsync(client, "/api/v1/subapps/weather/roles", "null");

        // Assert — every one answers the VALIDATION_ERROR envelope with the
        // body detail, and nothing is written.
        foreach (var response in new[] { notJson, empty, literalNull })
        {
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var raw = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(raw);
            var error = document.RootElement.GetProperty("error");
            error.GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");
            error.GetProperty("details").EnumerateArray()
                .Should().Contain(entry =>
                    entry.GetProperty("field").GetString() == "body" &&
                    entry.GetProperty("reason").GetString() == "invalid JSON or wrong shape");
        }

        await WithDbAsync(factory, db => db.AuditLogEntries.Should().BeEmpty(
            "a body the server could not read must not write anything"));
    }

    [Fact]
    public async Task Type_mismatched_body_gets_the_400_envelope()
    {
        // Arrange — syntactically valid JSON whose field has the wrong type
        // must land on the same body-detail 400, not a 500.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": 5, "role": "viewer" }""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        document.RootElement.GetProperty("error").GetProperty("details").EnumerateArray()
            .Should().Contain(entry => entry.GetProperty("field").GetString() == "body");

        await WithDbAsync(factory, db => db.AuditLogEntries.Should().BeEmpty());
    }

    [Fact]
    public async Task Empty_json_object_reports_the_field_errors_as_before()
    {
        // Arrange — {} deserializes FINE (both members absent), so it must
        // take the field-validation path (userSub/role details), NOT the
        // body-shape path. This pins the boundary between the two 400s.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await PutAsync(client, "/api/v1/subapps/weather/roles", "{}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        var details = document.RootElement.GetProperty("error").GetProperty("details");
        details.EnumerateArray()
            .Select(entry => entry.GetProperty("field").GetString())
            .Should().BeEquivalentTo(["userSub", "role"],
                "both missing fields are reported, and none of them is 'body'");

        await WithDbAsync(factory, db => db.AuditLogEntries.Should().BeEmpty());
    }

    [Fact]
    public async Task User_sub_over_the_column_cap_gets_the_400_envelope()
    {
        // Arrange — user_sub is capped at 64 characters in the database; a
        // longer value would be a guaranteed 500 at SaveChanges.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);
        var longSub = new string('u', 65);

        var response = await PutAsync(client, "/api/v1/subapps/weather/roles",
            $$"""{ "userSub": "{{longSub}}", "role": "viewer" }""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        document.RootElement.GetProperty("error").GetProperty("details").EnumerateArray()
            .Should().Contain(entry =>
                entry.GetProperty("field").GetString() == "userSub" &&
                entry.GetProperty("reason").GetString() == "must be at most 64 characters");

        await WithDbAsync(factory, db =>
        {
            db.UserSubAppRoles.Should().NotContain(r => r.UserSub == longSub);
            db.AuditLogEntries.Should().BeEmpty();
        });
    }

    // -- the effective (non-seed) admin path end to end ----------------------

    [Fact]
    public async Task Effective_sub_app_admin_grants_and_revokes_on_their_own_sub_app()
    {
        // Arrange — explicit-admin is NOT a seed admin; they hold an Admin
        // row on reports (factory-seeded), so the policy's effective-admin
        // branch must let them manage REPORTS end to end.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: "explicit-admin");

        var grant = await PutAsync(client, "/api/v1/subapps/reports/roles",
            """{ "userSub": "report-viewer", "role": "viewer" }""");

        grant.StatusCode.Should().Be(HttpStatusCode.OK);
        using var grantBody = await SubAppsEndpointTests.ParseAsync(grant);
        grantBody.RootElement.GetProperty("data")
            .GetProperty("role").GetString().Should().Be("viewer");

        await WithDbAsync(factory, async db =>
        {
            var reports = await db.SubApplications.SingleAsync(a => a.Key == "reports");
            (await db.UserSubAppRoles.CountAsync(
                    r => r.UserSub == "report-viewer" && r.SubApplicationId == reports.Id))
                .Should().Be(1);

            var audit = await db.AuditLogEntries.SingleAsync();
            audit.ActorSub.Should().Be("explicit-admin",
                "the audit row captures the ACTING admin, not the target user");
            audit.Action.Should().Be("role.granted");
            audit.Target.Should().Be("reports:report-viewer");
        });

        var revoke = await client.DeleteAsync("/api/v1/subapps/reports/roles/report-viewer");

        revoke.StatusCode.Should().Be(HttpStatusCode.OK);
        await WithDbAsync(factory, db =>
        {
            db.AuditLogEntries.Count(a => a.Action == "role.revoked").Should().Be(1);
            db.AuditLogEntries.Count(a => a.ActorSub == "explicit-admin").Should().Be(2,
                "grant and revoke were both performed by the effective admin");
        });
    }

    [Fact]
    public async Task Effective_sub_app_admin_cannot_manage_a_different_sub_app()
    {
        // Arrange — explicit-admin administers REPORTS only: the policy is
        // per sub-app, so managing weather must fail even though they are
        // an admin SOMEWHERE.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: "explicit-admin");

        var response = await PutAsync(client, "/api/v1/subapps/weather/roles",
            """{ "userSub": "someone", "role": "admin" }""");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await WithDbAsync(factory, db =>
        {
            db.UserSubAppRoles.Should().NotContain(r => r.UserSub == "someone");
            db.AuditLogEntries.Should().BeEmpty();
        });
    }

    [Fact]
    public async Task Seed_admin_can_mutate_a_disabled_sub_app()
    {
        // Arrange — legacy is DISABLED and the seed-admin grant intentionally
        // bypasses the disabled check (Task 6 decision log): they administer
        // the portal, so the endpoint operates on the existing registry row.
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await PutAsync(client, "/api/v1/subapps/legacy/roles",
            """{ "userSub": "legacy-ops", "role": "admin" }""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await WithDbAsync(factory, async db =>
        {
            var legacy = await db.SubApplications.SingleAsync(a => a.Key == "legacy");
            legacy.Enabled.Should().BeFalse();
            (await db.UserSubAppRoles.SingleAsync(
                    r => r.UserSub == "legacy-ops" && r.SubApplicationId == legacy.Id))
                .Role.Should().Be(SubAppRole.Admin);
            db.AuditLogEntries.Should().Contain(a =>
                a.Action == "role.granted" && a.Target == "legacy:legacy-ops");
        });
    }

    [Fact]
    public async Task Revoking_a_stored_none_row_records_a_null_role_in_the_audit_detail()
    {
        // Arrange — none-holder holds a stored SubAppRole.None row on broken:
        // bad seed data with no wire-vocabulary name, so the revocation's
        // audit detail must record role: null rather than a fabricated
        // "none".
        using var factory = await SubAppsEndpointTests.NewFactoryAsync();
        var client = SubAppsEndpointTests.Client(factory, sub: SubAppsEndpointTests.AdminSub);

        var response = await client.DeleteAsync("/api/v1/subapps/broken/roles/none-holder");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await WithDbAsync(factory, async db =>
        {
            var audit = await db.AuditLogEntries.SingleAsync();
            audit.Action.Should().Be("role.revoked");
            audit.Target.Should().Be("broken:none-holder");
            audit.Detail.Should().Be("""{"role":null}""");
        });
    }

    // -- helpers -----------------------------------------------------------

    private static async Task<HttpResponseMessage> PutAsync(
        HttpClient client, string uri, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PutAsync(uri, content);
    }

    private static async Task WithDbAsync(
        SubAppsPortalApiFactory factory, Func<PortalDbContext, Task> assertions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        await assertions(db);
    }

    /// <summary>Overload for assertion blocks with no awaits of their own —
    /// keeps the call sites free of compiler CS1998 noise.</summary>
    private static async Task WithDbAsync(
        SubAppsPortalApiFactory factory, Action<PortalDbContext> assertions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        assertions(db);
    }
}

/// <summary>
/// The registry-seed hosted service's behavior visible through the host: a
/// fresh API host booting against an empty store must end up with the
/// <see cref="Portal.Core.SeedData.SubAppRegistry"/> rows present — the
/// default role granting every authenticated user — with no fixture help
/// (the Core suite pins double-<c>SeedAsync</c> idempotency directly).
/// </summary>
public class RegistrySeedHostedServiceTests
{
    [Fact]
    public async Task A_fresh_host_seeds_the_registry_rows()
    {
        // Arrange — a factory with NO fixture seeding: the only registry
        // content must come from Program's hosted seeder at host start.
        await using var factory = new EmptyStoreFactory();
        var client = factory.CreateClient();

        // Act — an authenticated request exercises the pipeline; the seed
        // already happened before it.
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserSubHeader, "seed-checker");
        var response = await client.GetAsync("/api/v1/subapps");

        // Assert — the registry row exists exactly once and the default role
        // applies to the caller.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await SubAppsEndpointTests.ParseAsync(response);
        body.RootElement.GetProperty("data").GetProperty("subApps").EnumerateArray()
            .Select(app => (Key: app.GetProperty("key").GetString(), MyRole: app.GetProperty("myRole").GetString()))
            .Should().Contain(("weather", "viewer"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        (await db.SubApplications.CountAsync(app => app.Key == "weather")).Should().Be(1);
    }

    /// <summary>An authenticated-factory variant with an EMPTY store: no
    /// fixture rows at all, so the hosted seeder is the only writer.</summary>
    private sealed class EmptyStoreFactory : PortalApiTestFactory, IAsyncLifetime
    {
        private readonly InMemoryDatabaseRoot _databaseRoot = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<PortalDbContext>>();
                services.AddDbContext<PortalDbContext>(options =>
                    options.UseInMemoryDatabase("portal-tests-registry-seed", _databaseRoot)
                        .ConfigureWarnings(warnings => warnings.Ignore(
                            CoreEventId.ManyServiceProvidersCreatedWarning)));

                services.AddAuthentication(TestAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                        TestAuthHandler.SchemeName, _ => { });
            });

            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Portal:SeedAdmins"] = "",
                }));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
    }
}

/// <summary>
/// The seeder-failure tolerance contract: a host booting against an
/// UNREACHABLE database logs BOTH stage failures — the migrate failure,
/// then the seed failure (each stage owns its catch) — and CONTINUES to
/// start: <c>dotnet run</c> without Postgres must still answer the 401
/// challenge (the smoke contract), never fail the boot.
/// </summary>
public class SeederFailureToleranceTests
{
    [Fact]
    public async Task A_host_whose_database_is_unreachable_still_boots_and_answers_the_challenge()
    {
        // Arrange — Program's hosted seeder attempts the seed at host start
        // and fails (connection refused on the overridden endpoint); the
        // boot must survive it. The challenge path never touches the
        // DbContext, so a clean 401 envelope proves the host came all the
        // way up.
        await using var factory = new UnreachableDatabaseFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/subapps");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues("API-Version").Should().ContainSingle().Which.Should().Be("v1");
        await SubAppsEndpointTests.AssertErrorAsync(response, "AUTH_UNAUTHENTICATED",
            "Please check your login credentials and try again.");
    }

    /// <summary>Keeps Program's Npgsql registration AND its hosted seeder
    /// (no InMemory swap, no service removal), pointing the connection at a
    /// port nothing listens on so the seed attempt fails immediately
    /// (connection refused, not a connect timeout).</summary>
    private sealed class UnreachableDatabaseFactory : PortalApiTestFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Portal"] =
                        "Host=localhost;Port=1;Database=gts_portal;Username=portal;Password=unreachable",
                }));
        }
    }
}
