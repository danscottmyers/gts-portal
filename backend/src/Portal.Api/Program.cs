using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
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

builder.Services.AddDbContext<PortalDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Portal")));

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

// First protected endpoint (Task 6): the caller's identity and effective
// roles — the SPA Home screen's bootstrap data.
app.MapMeEndpoints();

// The sub-app registry (Task 7): the Home listing and the portal-admin role
// management endpoints, both answered in the envelope.
app.MapSubAppsEndpoints();

// Weather sub-app (Task 9): the today report and the location search, both
// gated by the per-sub-app role policy and answered in the envelope.
app.MapWeatherEndpoints();

app.Run();

// Makes the implicit Program type visible as a public entry point so that
// WebApplicationFactory<Program> resolves in integration tests (Task 6).
public partial class Program { }
