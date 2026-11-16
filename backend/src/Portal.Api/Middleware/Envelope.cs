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
    // Shared with ApiVersionMiddleware, which stamps it onto /api responses.
    internal const string ApiVersion = "v1";

    // Exactly three fractional digits and a trailing Z, always. The default
    // System.Text.Json DateTime writer emits a round-trippable form that drops
    // the fraction entirely when the milliseconds are zero, which the
    // standard's fixed yyyy-MM-ddTHH:mm:ss.fffZ shape forbids — hence a string
    // pre-formatted here rather than a DateTime serialized downstream.
    internal const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    /// <summary>
    /// Builds the meta block for a response. <paramref name="requestId"/> must
    /// already be normalized — pass <see cref="NormalizeRequestId"/> output so
    /// the log line and the envelope share one minted id.
    /// </summary>
    internal static EnvelopeMeta ForRequest(string requestId) =>
        new(FormatTimestamp(DateTime.UtcNow), ApiVersion, requestId);

    /// <summary>
    /// Formats an instant as ISO 8601 UTC with exactly three fractional digits
    /// and a trailing Z, invariant culture. Kind handling follows the
    /// project-wide UTC contract (PortalDbContext.NormalizeOnWrite on the
    /// write side): Utc passes through, Local is converted, and Unspecified is
    /// treated AS UTC. Production only ever passes DateTime.UtcNow.
    /// </summary>
    internal static string FormatTimestamp(DateTime value)
    {
        var normalized = value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value;
        return normalized.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Normalizes the pipeline's TraceIdentifier into the request id shared by
    /// the error log line and the envelope: the TraceIdentifier verbatim (it
    /// matches what the hosting logs emit for the same request), or a
    /// "req_"-prefixed GUID when none was supplied — the prefix marks minted
    /// ids.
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
    // The instant converters render data-payload DateTimes in the SAME fixed
    // .fffZ form as meta.timestamp — one timestamp shape across the whole API.
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters =
        {
            UtcInstantConverter.Instance,
            NullableUtcInstantConverter.Instance,
        },
    };

    private readonly int _statusCode;
    private readonly object? _data;
    private readonly EnvelopeError? _error;
    private readonly string? _requestId;

    private EnvelopeResult(int statusCode, object? data, EnvelopeError? error, string? requestId)
    {
        _statusCode = statusCode;
        _data = data;
        _error = error;
        _requestId = requestId;
    }

    public static EnvelopeResult Success(object? data) =>
        new(StatusCodes.Status200OK, data, error: null, requestId: null);

    public static EnvelopeResult Failure(int statusCode, string code, string message, object? details = null) =>
        new(statusCode, data: null, error: new EnvelopeError(code, message, details), requestId: null);

    /// <summary>
    /// Failure overload for GlobalErrorMiddleware, which logs and answers with
    /// the SAME requestId: pass the already-normalized id so the log line and
    /// the envelope can never carry different minted ids. The parameter order
    /// differs from the public overload — always call with named arguments.
    /// </summary>
    internal static EnvelopeResult Failure(int statusCode, string requestId, string code, string message) =>
        new(statusCode, data: null, error: new EnvelopeError(code, message), requestId);

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var requestId = _requestId ?? EnvelopeMeta.NormalizeRequestId(httpContext.TraceIdentifier);
        var meta = EnvelopeMeta.ForRequest(requestId);
        object envelope = _error is null
            ? new SuccessEnvelope(_data, meta)
            : new ErrorEnvelope(_error, meta);

        httpContext.Response.StatusCode = _statusCode;
        await httpContext.Response.WriteAsJsonAsync(envelope, SerializerOptions);
    }

    /// <summary>
    /// Data-payload DateTime members render in the invariant
    /// <c>yyyy-MM-ddTHH:mm:ss.fffZ</c> instant form (the same shape
    /// <see cref="EnvelopeMeta.FormatTimestamp"/> gives meta.timestamp), so
    /// every instant in an API response looks alike and the fraction is
    /// never silently dropped when it is zero. Kind handling follows the
    /// project-wide UTC contract: Utc passes through, Local converts,
    /// Unspecified is treated as UTC. Response-only — reads parse normally
    /// but the envelope serializer is never used to deserialize.
    /// </summary>
    private sealed class UtcInstantConverter : JsonConverter<DateTime>
    {
        public static readonly UtcInstantConverter Instance = new();

        public override DateTime Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDateTime();

        public override void Write(
            Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(EnvelopeMeta.FormatTimestamp(value));
    }

    /// <summary>Nullable twin — a null payload member stays null on the wire.</summary>
    private sealed class NullableUtcInstantConverter : JsonConverter<DateTime?>
    {
        public static readonly NullableUtcInstantConverter Instance = new();

        public override DateTime? Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null
                ? null
                : UtcInstantConverter.Instance.Read(ref reader, typeToConvert, options);

        public override void Write(
            Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
        {
            if (value.HasValue)
            {
                UtcInstantConverter.Instance.Write(writer, value.Value, options);
            }
            else
            {
                writer.WriteNullValue();
            }
        }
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
