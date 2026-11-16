namespace Portal.Api.Middleware;

/// <summary>
/// Sets the <c>API-Version</c> response header on every request under
/// <c>/api/</c> (Ashley API standard, versioning headers). Global for the
/// path prefix so success, error-envelope, challenge and plain-404 responses
/// all carry it — a client can read the serving version from any API
/// response. Registered right after routing, before any stage writes the
/// response, so header mutations are always safe.
/// </summary>
public sealed class ApiVersionMiddleware
{
    /// <summary>The header name the API standard mandates.</summary>
    internal const string HeaderName = "API-Version";

    private readonly RequestDelegate _next;

    public ApiVersionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.Headers[HeaderName] = EnvelopeMeta.ApiVersion;
        }

        await _next(context);
    }
}
