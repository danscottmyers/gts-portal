using Microsoft.AspNetCore.Authentication.JwtBearer;
using Portal.Api.Middleware;

namespace Portal.Api.Auth;

/// <summary>
/// The JwtBearer event set that turns authentication outcomes into the
/// response envelope (Ashley API standard): a missing or rejected token
/// becomes the 401 <see cref="AuthErrorCodes.Unauthenticated"/> envelope, a
/// failed authorization policy the 403 <see cref="AuthErrorCodes.PermissionDenied"/>
/// envelope. Auth envelopes are written HERE, not by GlobalErrorMiddleware —
/// these outcomes belong to the authentication handlers, which run before
/// (and outside) the error middleware's exception net. Messages are the
/// error standard's safe customer texts.
/// </summary>
public static class AuthenticationEnvelopeEvents
{
    /// <summary>
    /// Builds the event set for the Keycloak JWT bearer scheme.
    /// </summary>
    public static JwtBearerEvents Create() => new()
    {
        OnChallenge = async context =>
        {
            // Headers are already on the wire: neither the envelope nor even
            // a status change is possible, so leave the framework's default
            // challenge to proceed (do NOT mark handled).
            if (context.HttpContext.Response.HasStarted)
            {
                return;
            }

            // Suppress the default challenge — a bare 401 whose
            // WWW-Authenticate error details would leak token-validation
            // internals — and answer with the envelope as the whole body.
            context.HandleResponse();
            await WriteAsync(
                context.HttpContext,
                StatusCodes.Status401Unauthorized,
                AuthErrorCodes.Unauthenticated,
                AuthErrorMessages.Unauthenticated);
        },
        OnForbidden = async context =>
        {
            // Same HasStarted carve-out: nothing can be written, skip.
            if (context.HttpContext.Response.HasStarted)
            {
                return;
            }

            await WriteAsync(
                context.HttpContext,
                StatusCodes.Status403Forbidden,
                AuthErrorCodes.PermissionDenied,
                AuthErrorMessages.PermissionDenied);
        },
    };

    private static Task WriteAsync(HttpContext context, int statusCode, string code, string message) =>
        Results.Extensions.FailEnvelope(statusCode, code, message).ExecuteAsync(context);
}
