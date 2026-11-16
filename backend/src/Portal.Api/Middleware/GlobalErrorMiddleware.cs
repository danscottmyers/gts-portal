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
            // One normalized id shared by the log line and — when one is
            // written — the error envelope below.
            var requestId = EnvelopeMeta.NormalizeRequestId(context.TraceIdentifier);

            if (IsClientDisconnect(context, exception))
            {
                // The client is gone: nobody is reading, so a 500 envelope
                // cannot be delivered and the failure is not an application
                // error. Log quietly and let the server tear down the
                // connection.
                _logger.LogDebug(
                    exception,
                    "Client disconnected; request abandoned {RequestId} on {Method} {Path}",
                    requestId,
                    context.Request.Method,
                    context.Request.Path);
                throw;
            }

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

            await EnvelopeResult.Failure(
                statusCode: StatusCodes.Status500InternalServerError,
                requestId: requestId,
                code: ErrorCode,
                message: SafeMessage).ExecuteAsync(context);
        }
    }

    /// <summary>
    /// True when the failure is the client vanishing rather than the app
    /// misbehaving: either the request is already aborted, or the exception is
    /// an <see cref="OperationCanceledException"/> bound to the request's own
    /// abort token (TaskCanceledException derives from it, so it is covered).
    /// The CanBeCanceled guard keeps a bare tokenless cancellation from
    /// matching an unset request token. Cancellation from any OTHER source is
    /// NOT a client disconnect — unexpected cancellation still becomes a 500
    /// envelope.
    /// </summary>
    private static bool IsClientDisconnect(HttpContext context, Exception exception) =>
        context.RequestAborted.IsCancellationRequested
        || (exception is OperationCanceledException canceled
            && context.RequestAborted.CanBeCanceled
            && canceled.CancellationToken == context.RequestAborted);
}
