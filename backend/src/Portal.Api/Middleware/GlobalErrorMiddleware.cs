using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Portal.Api.Middleware;

/// <summary>
/// Last-chance handler for unhandled exceptions (design.md §9): logs the full
/// exception with the request's correlation id, then answers with the error
/// envelope carrying only the safe customer message — the exception type,
/// message and stack trace never reach the client.
/// </summary>
public sealed class GlobalErrorMiddleware
{
    private const string ErrorCode = "INTERNAL_ERROR";

    // The only message a client ever sees for an unhandled exception —
    // deliberately vague, per the Ashley error-handling standard.
    private const string SafeMessage = "Something went wrong on our end. We're working to fix it.";

    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalErrorMiddleware> _logger;

    public GlobalErrorMiddleware(RequestDelegate next, ILogger<GlobalErrorMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception exception)
        {
            var requestId = EnvelopeMeta.NormalizeRequestId(context.TraceIdentifier);
            _logger.LogError(
                exception,
                "Unhandled exception for request {RequestId} on {Method} {Path}",
                requestId,
                context.Request.Method,
                context.Request.Path);

            if (context.Response.HasStarted)
            {
                // Status and headers are already on the wire — no envelope can
                // be written. Surface the failure to the server rather than
                // corrupting the response stream.
                throw;
            }

            // Drop any bytes a failing stage buffered before throwing, so the
            // envelope is the whole body (same reset the framework's
            // ExceptionHandlerMiddleware performs).
            if (context.Response.Body.CanSeek)
            {
                context.Response.Body.SetLength(0);
            }

            await Results.Extensions.FailEnvelope(
                StatusCodes.Status500InternalServerError,
                ErrorCode,
                SafeMessage).ExecuteAsync(context);
        }
    }
}
