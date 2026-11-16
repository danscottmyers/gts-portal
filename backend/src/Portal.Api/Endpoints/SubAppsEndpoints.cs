using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Api.Auth;
using Portal.Api.Middleware;
using Portal.Core.Data;
using Portal.Core.Domain;
using Portal.Core.Permissions;
using Portal.Core.Time;

namespace Portal.Api.Endpoints;

/// <summary>
/// The sub-app registry endpoints (design.md §5/§6/§8):
///
/// <para><c>GET /api/v1/subapps</c> — every authenticated user; the SPA Home
/// screen's bootstrap data. Enabled sub-apps the caller holds ANY effective
/// role on (explicit grant or the registry's default role), each with its
/// <c>myRole</c> in the lowercase wire vocabulary, ordered by key. A portal
/// admin (<see cref="SeedAdminMatcher"/>) instead sees EVERY enabled sub-app
/// — they administer the portal, not just their grants — with
/// <c>isPortalAdmin: true</c> and their real (possibly null)
/// <c>myRole</c>: the synthetic grant exists only at policy time, so the
/// flag is the SPA's signal that Home filtering is
/// <c>myRole != null || isPortalAdmin</c>.</para>
///
/// <para><c>GET/PUT/DELETE /api/v1/subapps/{key}/roles</c> — role
/// management, gated by <see cref="RequireSubAppAdminExtensions"/>
/// (seed admin OR effective admin of that sub-app, resolved from the route
/// value). The registry ROWS are read from the database — the
/// <c>sub_applications</c> table is the source of truth; the static
/// <c>SubAppRegistry</c> is only its initial content, applied by the
/// startup seeder. Every mutation writes an <c>audit_log</c> row capturing
/// the ACTING admin (<c>actor_sub</c>), never the target user. PUT reads
/// its body explicitly so a malformed or mistyped payload answers the
/// <c>VALIDATION_ERROR</c> envelope instead of escaping as a 500.</para>
///
/// Wire error codes (design.md §9 + the safe customer texts):
/// <list type="bullet">
/// <item><c>SUB_APP_NOT_FOUND</c> (404) — the route named an unknown
/// registry key.</item>
/// <item><c>VALIDATION_ERROR</c> (400) — the request body failed shape
/// checks.</item>
/// </list>
/// </summary>
public static class SubAppsEndpoints
{
    public static IEndpointConventionBuilder MapSubAppsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/subapps");

        // The listing is for every authenticated user — the caller's own
        // roles decide what it contains.
        group.MapGet("/", ListSubAppsAsync).RequireAuthorization();

        // Role management sits on a parameterized route, so its policy is
        // applied at GROUP level and resolves the sub-app key from the route
        // values per request (the same structural invariant the weather
        // group's role policy establishes: every route added here is
        // protected without remembering to decorate it).
        var roles = group.MapGroup("/{key}/roles");
        roles.RequireSubAppAdmin();

        roles.MapGet("/", ListRolesAsync);
        roles.MapPut("/", GrantRoleAsync);
        roles.MapDelete("/{userSub}", RevokeRoleAsync);

        return group;
    }

    private static async Task<IResult> ListSubAppsAsync(
        ClaimsPrincipal user,
        IRoleResolver roleResolver,
        SeedAdminMatcher seedAdminMatcher,
        PortalDbContext db,
        CancellationToken cancellationToken)
    {
        // The role model keys everything by the Keycloak subject; an
        // authenticated principal without one is unusable — answer the
        // 401 envelope rather than crash or leak a 500.
        var sub = user.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Extensions.FailEnvelope(
                StatusCodes.Status401Unauthorized,
                AuthErrorCodes.Unauthenticated,
                AuthErrorMessages.Unauthenticated);
        }

        var preferredUsername = user.FindFirst("preferred_username")?.Value;
        var isPortalAdmin = seedAdminMatcher.IsSeedAdmin(sub, preferredUsername);

        // Effective roles come from the resolver (explicit grants first,
        // default roles otherwise, stored None rows already filtered at the
        // single choke point); the registry rows come from the database.
        var effectiveRoles = await roleResolver.GetEffectiveRolesAsync(sub, cancellationToken);
        var enabledSubApps = await db.SubApplications
            .AsNoTracking()
            .Where(app => app.Enabled)
            .ToListAsync(cancellationToken);

        var items = enabledSubApps
            .Where(app => isPortalAdmin || effectiveRoles.ContainsKey(app.Key))
            .OrderBy(app => app.Key, StringComparer.Ordinal)
            .Select(app => new SubAppSummary(
                app.Key,
                app.Name,
                app.Icon,
                app.Route,
                effectiveRoles.TryGetValue(app.Key, out var role)
                    ? RoleWireNames.ToWireName(role)
                    : null))
            .ToList();

        return Results.Extensions.OkEnvelope(new SubAppsResponse(isPortalAdmin, items));
    }

    private static async Task<IResult> ListRolesAsync(
        string key,
        PortalDbContext db,
        CancellationToken cancellationToken)
    {
        var subApp = await FindSubAppAsync(db, key, cancellationToken);
        if (subApp is null)
        {
            return NotFound(key);
        }

        var rows = await db.UserSubAppRoles
            .AsNoTracking()
            .Where(r => r.SubApplicationId == subApp.Id && r.Role != SubAppRole.None)
            .Select(r => new { r.UserSub, r.Role })
            .ToListAsync(cancellationToken);

        // Role descending (Admin first), then user-sub ascending by ORDINAL —
        // the deterministic order the Role Admin screen renders in. Sorted in
        // memory: a database ORDER BY would defer to the server's collation,
        // while the repo's other orderings pin Ordinal (a sub-app's grant
        // list is at most a few hundred rows).
        var assignments = rows
            .OrderByDescending(r => r.Role)
            .ThenBy(r => r.UserSub, StringComparer.Ordinal)
            .Select(r => new SubAppRoleAssignment(r.UserSub, RoleWireNames.ToWireName(r.Role)))
            .ToList();

        return Results.Extensions.OkEnvelope(assignments);
    }

    private static async Task<IResult> GrantRoleAsync(
        string key,
        HttpRequest httpRequest,
        ClaimsPrincipal user,
        PortalDbContext db,
        IClock clock,
        CancellationToken cancellationToken)
    {
        // The body is read EXPLICITLY instead of letting the framework's
        // parameter binder throw past the endpoint: malformed JSON, a
        // mistyped field or a literal null body would otherwise escape as a
        // 500. The failure contract is the VALIDATION_ERROR envelope.
        var request = await ReadGrantRoleRequestAsync(httpRequest, cancellationToken);
        if (request is null)
        {
            return Results.Extensions.FailEnvelope(
                StatusCodes.Status400BadRequest,
                SubAppErrorCodes.ValidationError,
                SubAppErrorMessages.ValidationError,
                new[] { new ValidationErrorDetail("body", "invalid JSON or wrong shape") });
        }

        // Validation first (mirrors the weather endpoints): the request's
        // shape is checked before any database call, every offending field
        // reported at once. The userSub length cap matches the
        // user_sub_app_roles.user_sub column (64) — a longer value would be
        // a guaranteed 500 at SaveChanges on Postgres. The {key} route
        // segment needs no such check: a wrong key resolves to the 404
        // envelope before any write.
        var role = ParseRole(request.Role);
        var errors = new List<ValidationErrorDetail>();
        if (string.IsNullOrWhiteSpace(request.UserSub))
        {
            errors.Add(new ValidationErrorDetail("userSub", "required"));
        }
        else if (request.UserSub.Length > UserSubMaxLength)
        {
            errors.Add(new ValidationErrorDetail(
                "userSub", $"must be at most {UserSubMaxLength} characters"));
        }

        if (role is null)
        {
            errors.Add(new ValidationErrorDetail("role", "must be viewer, contributor or admin"));
        }

        if (errors.Count > 0)
        {
            return Results.Extensions.FailEnvelope(
                StatusCodes.Status400BadRequest,
                SubAppErrorCodes.ValidationError,
                SubAppErrorMessages.ValidationError,
                errors);
        }

        // The gate above established that both fields are usable; hand the
        // compiler the same fact without a null-forgiving operator.
        var granted = role.GetValueOrDefault();

        var subApp = await db.SubApplications
            .SingleOrDefaultAsync(app => app.Key == key, cancellationToken);
        if (subApp is null)
        {
            return NotFound(key);
        }

        // Upsert by (user, sub-app) — the table's unique index guarantees at
        // most one row, and the Role Admin screen updates in place.
        var grant = await db.UserSubAppRoles.SingleOrDefaultAsync(
            r => r.UserSub == request.UserSub && r.SubApplicationId == subApp.Id,
            cancellationToken);
        if (grant is null)
        {
            grant = new UserSubAppRole
            {
                UserSub = request.UserSub,
                SubApplicationId = subApp.Id,
                Role = granted,
            };
            db.UserSubAppRoles.Add(grant);
        }
        else
        {
            grant.Role = granted;
        }

        db.AuditLogEntries.Add(new AuditLogEntry
        {
            // The audit row captures the ACTING admin. A seed admin matched
            // by preferred_username may carry no sub claim, so the actor
            // falls back through the identity chain rather than blanking.
            ActorSub = user.FindFirst("sub")?.Value
                ?? user.FindFirst("preferred_username")?.Value
                ?? string.Empty,
            Action = "role.granted",
            Target = $"{subApp.Key}:{request.UserSub}",
            Detail = AuditDetail(granted),
            OccurredAt = clock.UtcNow,
        });

        await db.SaveChangesAsync(cancellationToken);

        return Results.Extensions.OkEnvelope(
            new SubAppRoleAssignment(request.UserSub, RoleWireNames.ToWireName(granted)));
    }

    private static async Task<IResult> RevokeRoleAsync(
        string key,
        string userSub,
        ClaimsPrincipal user,
        PortalDbContext db,
        IClock clock,
        CancellationToken cancellationToken)
    {
        var subApp = await db.SubApplications
            .SingleOrDefaultAsync(app => app.Key == key, cancellationToken);
        if (subApp is null)
        {
            return NotFound(key);
        }

        var grant = await db.UserSubAppRoles.SingleOrDefaultAsync(
            r => r.UserSub == userSub && r.SubApplicationId == subApp.Id,
            cancellationToken);
        if (grant is not null)
        {
            db.UserSubAppRoles.Remove(grant);
            db.AuditLogEntries.Add(new AuditLogEntry
            {
                ActorSub = user.FindFirst("sub")?.Value
                    ?? user.FindFirst("preferred_username")?.Value
                    ?? string.Empty,
                Action = "role.revoked",
                Target = $"{subApp.Key}:{userSub}",
                Detail = AuditDetail(grant.Role),
                OccurredAt = clock.UtcNow,
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        // Idempotent by contract: revoking an already-absent grant changes
        // nothing, so it is a success with a null data payload — and writes
        // no audit row, because audit_log records changes, not no-ops.
        return Results.Extensions.OkEnvelope(null);
    }

    /// <summary>Looks a registry row up by key, respecting the route's
    /// URL-decoded value.</summary>
    private static Task<SubApplication?> FindSubAppAsync(
        PortalDbContext db, string key, CancellationToken cancellationToken) =>
        db.SubApplications.AsNoTracking()
            .SingleOrDefaultAsync(app => app.Key == key, cancellationToken);

    /// <summary>
    /// Reads and deserializes the PUT body. Returns null — mapped to the
    /// 400 <c>body</c> detail by the caller — when the payload is not
    /// syntactically valid JSON, carries a mistyped field
    /// (<c>{"userSub": 5}</c>), is a literal <c>null</c>, or is empty.
    /// Cancellation is deliberately NOT caught: a client disconnect still
    /// propagates to <see cref="GlobalErrorMiddleware"/>'s carve-out. The
    /// only current body-bound endpoint is this PUT, so the reader lives
    /// here rather than in shared infrastructure.
    /// </summary>
    private static async Task<GrantRoleRequest?> ReadGrantRoleRequestAsync(
        HttpRequest httpRequest, CancellationToken cancellationToken)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<GrantRoleRequest>(
                httpRequest.Body, RequestJsonOptions, cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The request-reading twin of the envelope's serialization contract:
    /// camelCase property names, matched case-insensitively — the same shape
    /// the framework's minimal-API binder accepted before the body was read
    /// explicitly here.
    /// </summary>
    private static readonly JsonSerializerOptions RequestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// The <c>user_sub</c> column cap (<see cref="PortalDbContext"/>,
    /// <c>user_sub_app_roles</c>). Enforced on the PUT body because a longer
    /// value is a guaranteed 500 at SaveChanges on Postgres.
    /// </summary>
    private const int UserSubMaxLength = 64;

    private static IResult NotFound(string key) => Results.Extensions.FailEnvelope(
        StatusCodes.Status404NotFound,
        SubAppErrorCodes.SubAppNotFound,
        SubAppErrorMessages.SubAppNotFound);

    /// <summary>
    /// Parses the wire role vocabulary (lowercase, but parsing is
    /// case-insensitive so hand-written clients are not tripped by
    /// casing); null means "not one of the three roles".
    /// </summary>
    private static SubAppRole? ParseRole(string? role) => role?.ToLowerInvariant() switch
    {
        "viewer" => SubAppRole.Viewer,
        "contributor" => SubAppRole.Contributor,
        "admin" => SubAppRole.Admin,
        _ => null,
    };

    /// <summary>
    /// The audit row's detail payload: the granted/revoked wire role as a
    /// JSON string. A stored <see cref="SubAppRole.None"/> row has no name in
    /// the wire vocabulary ("none" is not a grantable role), so its detail
    /// records <c>role: null</c> — the shape stays constant (exactly one
    /// role key) while never fabricating a wire role that does not exist.
    /// </summary>
    private static string AuditDetail(SubAppRole role) =>
        JsonSerializer.Serialize(new
        {
            role = role == SubAppRole.None ? null : (string?)RoleWireNames.ToWireName(role),
        });
}

/// <summary>Response body of <c>GET /api/v1/subapps</c> (serialized camelCase).</summary>
public sealed record SubAppsResponse(bool IsPortalAdmin, IReadOnlyList<SubAppSummary> SubApps);

/// <summary>One registry entry of the /subapps listing. <c>MyRole</c> is the
/// caller's effective role in the lowercase wire vocabulary, or null when
/// they hold no grant and the sub-app defines no default (portal admins see
/// such rows; <c>IsPortalAdmin</c> tells the SPA they can manage).</summary>
public sealed record SubAppSummary(
    string Key,
    string Name,
    string? Icon,
    string Route,
    string? MyRole);

/// <summary>One role assignment as the wire carries it.</summary>
public sealed record SubAppRoleAssignment(string UserSub, string Role);

/// <summary>Request body of <c>PUT /api/v1/subapps/{key}/roles</c>.</summary>
public sealed record GrantRoleRequest(string UserSub, string Role);

/// <summary>Wire error codes of the sub-app registry endpoints. Stable
/// contract — the SPA switches on these.</summary>
public static class SubAppErrorCodes
{
    /// <summary>404 — the route named a sub-app key that is not in the registry.</summary>
    public const string SubAppNotFound = "SUB_APP_NOT_FOUND";

    /// <summary>400 — the request body failed a shape check.</summary>
    public const string ValidationError = "VALIDATION_ERROR";
}

/// <summary>
/// The error standard's safe customer texts for the registry outcomes — the
/// only messages a client ever sees for them.
/// </summary>
public static class SubAppErrorMessages
{
    public const string SubAppNotFound = "The requested sub-app does not exist.";

    public const string ValidationError = "One or more request parameters are invalid.";
}
