using Microsoft.Extensions.Configuration;
using Portal.Api.Middleware;

namespace Portal.Api.Endpoints;

/// <summary>
/// <c>GET /api/v1/config</c> — PUBLIC runtime configuration for the SPA boot
/// (P6M deployment standard: one image digest serves every environment, so
/// nothing environment-specific may be baked at build time). Returns the
/// OIDC authority and client id sourced from configuration
/// (<c>Authentication:Keycloak:*</c>); per-environment values arrive via the
/// platform's config, not the build. These are URLs and an id — deliberately
/// NOT secrets (the same values ship inside every SPA bundle today); the
/// signing keys and any credential stay server-side.
///
/// Unauthenticated by design: the SPA fetches this BEFORE any sign-in exists
/// (it is what teaches the SPA where to sign in). Answered in the standard
/// envelope, with <c>Cache-Control: public, max-age=300</c> on the success
/// response only — the misconfiguration 500 carries no cache directive (a
/// cached failure would hide the recovery) — because the values are stable
/// per environment, so the boot fetch should not be reissued on every
/// reload while still picking up a changed realm within minutes.
/// </summary>
public static class PortalConfigEndpoints
{
    /// <summary>Error code for a host booted without the OIDC config keys —
    /// a deployment bug, surfaced as the safe-customer 500 envelope.</summary>
    public const string MisconfiguredCode = "CONFIGURATION_MISSING";

    /// <summary>How long a client may reuse a /config response (seconds).</summary>
    internal const int CacheSeconds = 300;

    public static IEndpointConventionBuilder MapPortalConfigEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/v1/config", (HttpContext httpContext, IConfiguration configuration) =>
        {
            var authority = configuration["Authentication:Keycloak:Authority"];
            var clientId = configuration["Authentication:Keycloak:ClientId"];

            if (string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(clientId))
            {
                // Deliberately NO Cache-Control on this path: an error
                // response that advertised itself cacheable would pin the
                // failure at every proxy for the whole max-age window
                // (pinned by PortalConfigEndpointsTests). The header is set
                // below, on the success path only.
                return Results.Extensions.FailEnvelope(
                    StatusCodes.Status500InternalServerError,
                    MisconfiguredCode,
                    "The portal is not configured correctly. Contact your administrator.");
            }

            // Safe to set before the envelope writes: the response has not
            // started and the endpoint produces exactly one body. The
            // misconfiguration branch returned above, so the directive
            // reaches only the 200.
            httpContext.Response.Headers.CacheControl = $"public, max-age={CacheSeconds}";

            return Results.Extensions.OkEnvelope(new PortalConfigResponse(authority, clientId));
        });
}

/// <summary>Response body of <c>GET /api/v1/config</c> (serialized camelCase).</summary>
public sealed record PortalConfigResponse(string Authority, string ClientId);
