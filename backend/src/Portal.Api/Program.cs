using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Portal.Api;
using Portal.Api.Auth;
using Portal.Api.Endpoints;
using Portal.Api.Middleware;
using Portal.Core.Data;
using Portal.Core.Permissions;
using Portal.Core.Time;
using Portal.Modules.Weather;

var builder = WebApplication.CreateBuilder(args);

// Postgres connection (P6M deployment standard, Backing Services): on the
// platform the CNPG grant (resourceRequirements, resourceName: portal)
// INJECTS the connection details as PORTAL_* environment variables and the
// application assembles the string itself — connection details are never
// hand-configured in a manifest, an env file or spec.config. Locally the
// variables are absent and the conventional ConnectionStrings:Portal key
// (dev appsettings) decides, exactly as before. Resolved EAGERLY so a
// partial injection fails the boot loudly instead of mis-keying the first
// database request. (PortalConnectionStringTests pin every branch.)
var portalConnectionString = PortalConnectionString.Resolve(
    host: Environment.GetEnvironmentVariable(PortalConnectionString.HostVariableEnv),
    port: Environment.GetEnvironmentVariable(PortalConnectionString.PortVariableEnv),
    database: Environment.GetEnvironmentVariable(PortalConnectionString.DatabaseVariableEnv),
    username: Environment.GetEnvironmentVariable(PortalConnectionString.UsernameVariableEnv),
    password: Environment.GetEnvironmentVariable(PortalConnectionString.PasswordVariableEnv),
    fallback: builder.Configuration.GetConnectionString("Portal"));

builder.Services.AddDbContext<PortalDbContext>(options =>
    options.UseNpgsql(portalConnectionString));

// Readiness probe (P6M deployment standard, Health Checks): a basic static
// healthy check — the standard explicitly accepts a static response to start
// with, and a dependency check that fails when Postgres blips would take
// every replica out of rotation at once. Real dependency checks come later,
// and only checks that SHOULD take the pod out of rotation.
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["readiness"]);

// design.md §6 — the security core: effective-role resolution from the
// portal DB, and its authorization handler (resolved from DI per pass, so
// the scoped resolver flows through). The seed-admin matcher is stateless
// over IConfiguration and shared by the handler and /me so the two surfaces
// cannot drift.
builder.Services.AddScoped<IRoleResolver, RoleResolver>();
builder.Services.AddSingleton<SeedAdminMatcher>();
builder.Services.AddScoped<IAuthorizationHandler, SubAppRoleHandler>();

// The app-wide clock (design.md §9: server-side time only, never the
// device's). The abstraction lives in Portal.Core (moved there in Task 7 so
// the portal's audit timestamps share the weather module's seam); the
// composition root registers it because more than one layer now consumes it.
builder.Services.AddSingleton<IClock>(SystemClock.Instance);

// The registry seed (design.md §5): the sub_applications table is the
// source of truth and SubAppRegistry is its initial content, applied
// insert-if-missing at every host start — with migrations auto-applied
// ahead of it, so `docker compose up -d && dotnet run` bootstraps a fresh
// database with no manual `dotnet ef database update`.
builder.Services.AddHostedService<RegistrySeedHostedService>();

// The weather module owns everything NWS-shaped (design.md §5/§7): options
// with fail-fast validation, the typed upstream clients with their resilience
// chains, the report cache and the request-facing service. The host only
// maps its endpoints below.
builder.Services.AddWeatherModule(builder.Configuration);

// Keycloak JWT bearer (design.md §6): the SPA sends Authorization: Bearer
// with a Keycloak access token; the API validates issuer, audience and
// signature against the realm. Values come from configuration providers
// only — dev defaults in appsettings.Development.json, real values from
// Key Vault/environment on P6M — nothing is hardcoded here.
var keycloakAuthority = builder.Configuration["Authentication:Keycloak:Authority"];
var keycloakAudience = builder.Configuration["Authentication:Keycloak:Audience"];

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Raw Keycloak claim names ("sub", "preferred_username") instead of
        // the JWT handler's inbound claim mapping — the role handler and
        // /me read deterministic claims.
        options.MapInboundClaims = false;
        options.Authority = keycloakAuthority;

        // Pin the validations the design mandates. These are the defaults;
        // stating them keeps the security posture visible instead of
        // inherited from a base class nobody reads.
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = keycloakAuthority,
            ValidAudience = keycloakAudience,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
        };

        // Development only: the local Keycloak realm runs on plain http
        // (http://localhost:8080/realms/...), which the default
        // RequireHttpsMetadata=true refuses. Non-dev keeps the secure
        // default; the relaxation lives here next to the options it touches
        // and is never committed as configuration.
        if (builder.Environment.IsDevelopment())
        {
            options.RequireHttpsMetadata = false;
        }

        // 401/403 responses are the envelope (Ashley API standard), written
        // by the auth events themselves — not by GlobalErrorMiddleware,
        // which owns unexpected exceptions only.
        options.Events = AuthenticationEnvelopeEvents.Create();
    });

builder.Services.AddAuthorization();

var app = builder.Build();

// First in the pipeline: nothing later can throw past it, so no unhandled
// failure ever escapes as a bare 500 (design.md §9). Unmatched routes still
// fall through to the framework's plain 404 — endpoints wrap themselves in
// the envelope as they arrive (Tasks 7/9).
app.UseMiddleware<GlobalErrorMiddleware>();

app.UseRouting();

// API-Version on every /api response (Ashley API standard, versioning
// headers) — challenge and error responses included. Runs after routing and
// before any stage writes the response, so header mutation is always safe.
app.UseMiddleware<ApiVersionMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

// Merged-serve mode (P6M deployment standard): ONE image serves the SPA and
// the API. The SPA is present only when the image copied frontend/dist to
// {ContentRoot}/wwwroot — the container build does; local development
// (`dotnet run` on :5000 + the Vite dev server on :5173 with its /api
// proxy) has no wwwroot, so this block no-ops and the host stays API-only.
// Gated on the DIRECTORY (not WebRootPath, which can be null-shaped by
// hosting layers) so the mode is a fact of the filesystem, not of config.
//
// Placement: AFTER the auth middleware, per the platform guidance — static
// file requests already passed authentication (a no-op for the anonymous
// browser) and authorization (no endpoint, so nothing to authorize), and
// the SPA assets stay the PUBLIC login surface while every /api endpoint
// keeps its own RequireAuthorization. StaticFiles short-circuits only when
// the requested path is a real file under wwwroot.
var spaRoot = Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
if (Directory.Exists(spaRoot))
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

// First protected endpoint (Task 6): the caller's identity and effective
// roles — the SPA Home screen's bootstrap data.
app.MapMeEndpoints();

// Public runtime config (P6M deployment standard: one digest serves every
// environment, so NOTHING environment-specific may be baked at build time).
// The SPA bootstraps its OIDC authority/client id from here (keycloak
// URLs/ids are configuration, not secrets). Envelope format, cacheable.
app.MapPortalConfigEndpoints();

// The sub-app registry (Task 7): the Home listing and the portal-admin role
// management endpoints, both answered in the envelope.
app.MapSubAppsEndpoints();

// Weather sub-app (Task 9): the today report and the location search, both
// gated by the per-sub-app role policy and answered in the envelope.
app.MapWeatherEndpoints();

// Readiness probe (P6M deployment standard, Health Checks): /health/readiness
// on the DEDICATED health port only, no auth, plain response (the probe
// contract — NOT the API envelope). The port comes from configuration
// (default 8081) and must match the second ASPNETCORE_URLS binding the
// container sets; locally launchSettings binds both :5000 and :8081.
// RequireHost("*:8081") makes the endpoint host-specific: on the app port
// the probe path is NOT routed (see HealthEndpointsTests).
var healthPort = builder.Configuration["HealthChecks:Port"] ?? "8081";
app.MapHealthChecks("/health/readiness").RequireHost($"*:{healthPort}");

// API 404s stay API 404s in merged-serve mode: without this catch-all the
// SPA fallback below would answer EVERY unmatched path — including
// /api/* — with index.html and 200, which would corrupt the API's surface
// (a client asking for a nonexistent endpoint must never receive HTML).
// Endpoint routing resolves the more specific literal-prefix catch-all
// over the fallback, so unmatched /api/* keeps the plain framework 404
// exactly as in API-only mode (decision log, 2026-11-16 — 404s stay
// plain, not enveloped). Same guard for /health/*: a probe pointed at the
// wrong port must not be answered with a 200 HTML page.
if (Directory.Exists(spaRoot))
{
    app.Map("/api/{**catch}", () => Results.NotFound());
    app.Map("/health/{**catch}", () => Results.NotFound());

    // SPA fallback last: any unmatched non-file GET serves the shell so
    // client-side routing works on deep links (/weather, /role-admin).
    app.MapFallbackToFile("index.html");
}

app.Run();

// Makes the implicit Program type visible as a public entry point so that
// WebApplicationFactory<Program> resolves in integration tests (Task 6).
public partial class Program { }
