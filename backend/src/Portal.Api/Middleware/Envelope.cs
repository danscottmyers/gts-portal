using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

namespace Portal.Api.Middleware;

/// <summary>
/// The response envelope's meta block, shared shape for success and error
/// responses (Ashley API standard): <c>{ timestamp, version, requestId }</c>.
/// </summary>
public sealed record EnvelopeMeta(
    [property: JsonPropertyName("timestamp")] string Timestamp,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("requestId")] string RequestId)
{
    // "v1" until versioning becomes dynamic (the API standard versions by URL
    // path, /v{major}); move this to configuration if that ever changes.
    private const string ApiVersion = "v1";

    // Exactly three fractional digits and a trailing Z, always. The default
    // System.Text.Json DateTime writer emits a round-trippable form that drops
    // the fraction entirely when the milliseconds are zero, which the
    // standard's fixed yyyy-MM-ddTHH:mm:ss.fffZ shape forbids — hence a string
    // pre-formatted here rather than a DateTime serialized downstream.
    internal const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    /// <summary>Builds the meta block for the current request.</summary>
    public static EnvelopeMeta ForRequest(string? traceIdentifier) =>
        new(FormatTimestamp(DateTime.UtcNow), ApiVersion, NormalizeRequestId(traceIdentifier));

    /// <summary>
    /// Formats an instant as ISO 8601 UTC with exactly three fractional digits
    /// and a trailing Z, invariant culture. Non-UTC inputs are converted.
    /// </summary>
    internal static string FormatTimestamp(DateTime value) =>
        value.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Uses the pipeline's TraceIdentifier verbatim so the id matches what the
    /// hosting logs emit for the same request; when none was supplied it mints
    /// a "req_"-prefixed GUID so every response stays correlatable.
    /// </summary>
    internal static string NormalizeRequestId(string? traceIdentifier) =>
        string.IsNullOrWhiteSpace(traceIdentifier)
            ? $"req_{Guid.NewGuid():N}"
            : traceIdentifier;
}

/// <summary>Error body: <c>{ code, message, details? }</c> — details omitted when there are none.</summary>
public sealed record EnvelopeError(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("details")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    object? Details = null);

/// <summary>Success envelope root: <c>{ data, meta }</c>.</summary>
public sealed record SuccessEnvelope(
    [property: JsonPropertyName("data")] object? Data,
    [property: JsonPropertyName("meta")] EnvelopeMeta Meta);

/// <summary>Error envelope root: <c>{ error, meta }</c>.</summary>
public sealed record ErrorEnvelope(
    [property: JsonPropertyName("error")] EnvelopeError Error,
    [property: JsonPropertyName("meta")] EnvelopeMeta Meta);

/// <summary>
/// Writes a success or error envelope to the response. Meta is built at
/// execution time: the requestId must come from the live request and the
/// timestamp from the moment the response is produced.
/// </summary>
internal sealed class EnvelopeResult : IResult
{
    // Payload objects under `data` and `details` serialize camelCase; the
    // envelope's own property names are pinned by JsonPropertyName above.
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly int _statusCode;
    private readonly object? _data;
    private readonly EnvelopeError? _error;

    private EnvelopeResult(int statusCode, object? data, EnvelopeError? error)
    {
        _statusCode = statusCode;
        _data = data;
        _error = error;
    }

    public static EnvelopeResult Success(object? data) =>
        new(StatusCodes.Status200OK, data, error: null);

    public static EnvelopeResult Failure(int statusCode, string code, string message, object? details = null) =>
        new(statusCode, data: null, error: new EnvelopeError(code, message, details));

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var meta = EnvelopeMeta.ForRequest(httpContext.TraceIdentifier);
        object envelope = _error is null
            ? new SuccessEnvelope(_data, meta)
            : new ErrorEnvelope(_error, meta);

        httpContext.Response.StatusCode = _statusCode;
        await httpContext.Response.WriteAsJsonAsync(envelope, SerializerOptions);
    }
}

/// <summary>
/// Envelope helpers on <see cref="IResultExtensions"/> so endpoints call them
/// as <c>Results.Extensions.OkEnvelope(...)</c> / <c>...FailEnvelope(...)</c>.
/// Status-specific helpers beyond these two are added only when an endpoint
/// actually needs them.
/// </summary>
public static class EnvelopeExtensions
{
    /// <summary>200 with the success envelope <c>{ data, meta }</c>.</summary>
    public static IResult OkEnvelope(this IResultExtensions resultExtensions, object? data) =>
        EnvelopeResult.Success(data);

    /// <summary>
    /// The error envelope <c>{ error: { code, message, details? }, meta }</c>
    /// at the given status; details are omitted from the body when null.
    /// </summary>
    public static IResult FailEnvelope(
        this IResultExtensions resultExtensions,
        int statusCode,
        string code,
        string message,
        object? details = null) =>
        EnvelopeResult.Failure(statusCode, code, message, details);
}
