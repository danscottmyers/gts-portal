using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Portal.Api.Middleware;

namespace Portal.Api.Tests.Middleware;

/// <summary>
/// Pins the response envelope wire contract from the Ashley API standard:
/// success <c>{ data, meta }</c> and error <c>{ error, meta }</c>, with
/// <c>meta.timestamp</c> always ISO 8601 UTC in exactly
/// <c>yyyy-MM-ddTHH:mm:ss.fffZ</c> form — System.Text.Json's default
/// DateTime writer would drop the fraction entirely when the milliseconds
/// happen to be zero, so the custom format is pinned directly. Tests drive
/// the real <see cref="IResult.ExecuteAsync"/> path over a
/// <see cref="DefaultHttpContext"/>; no server needed.
/// </summary>
public class EnvelopeTests
{
    /// <summary>The exact timestamp shape the API standard mandates.</summary>
    internal const string TimestampPattern = "^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}\\.\\d{3}Z$";

    [Fact]
    public async Task OkEnvelope_returns_200_with_data_and_full_meta()
    {
        // Arrange
        var (context, _) = Capture();
        context.TraceIdentifier = "req_test-123";

        // Act
        var document = await ExecuteAsync(Results.Extensions.OkEnvelope(new { current = 72 }), context);

        // Assert
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.ContentType.Should().Be("application/json; charset=utf-8");

        document.RootElement.GetProperty("data").GetProperty("current").GetInt32().Should().Be(72);

        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(TimestampPattern);
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("requestId").GetString().Should().Be("req_test-123");
    }

    [Fact]
    public async Task OkEnvelope_serializes_null_data_as_null_rather_than_omitting_it()
    {
        // Arrange — the envelope contract keeps `data` present even when the
        // payload itself is null, so clients never branch on a missing key.
        var (context, _) = Capture();

        // Act
        var document = await ExecuteAsync(Results.Extensions.OkEnvelope(null), context);

        // Assert
        document.RootElement.TryGetProperty("data", out var data).Should().BeTrue();
        data.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task FailEnvelope_writes_the_error_envelope_at_the_requested_status_and_omits_null_details()
    {
        // Arrange
        var (context, _) = Capture();
        context.TraceIdentifier = "req_test-123";

        // Act
        var document = await ExecuteAsync(
            Results.Extensions.FailEnvelope(
                StatusCodes.Status422UnprocessableEntity,
                "DOMAIN_UNSUPPORTED_LOCATION",
                "Only U.S. locations are supported."),
            context);

        // Assert
        context.Response.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        context.Response.ContentType.Should().Be("application/json; charset=utf-8");

        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("DOMAIN_UNSUPPORTED_LOCATION");
        error.GetProperty("message").GetString().Should().Be("Only U.S. locations are supported.");
        error.TryGetProperty("details", out _).Should().BeFalse();

        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("requestId").GetString().Should().Be("req_test-123");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(TimestampPattern);
    }

    [Fact]
    public async Task FailEnvelope_carries_details_when_provided()
    {
        // Arrange
        var (context, _) = Capture();

        // Act
        var document = await ExecuteAsync(
            Results.Extensions.FailEnvelope(
                StatusCodes.Status400BadRequest,
                "VALIDATION_ERROR",
                "The location is out of range.",
                new { field = "lon", reason = "outside [-180, 180]" }),
            context);

        // Assert
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");
        error.GetProperty("details").GetProperty("field").GetString().Should().Be("lon");
        error.GetProperty("details").GetProperty("reason").GetString().Should().Be("outside [-180, 180]");
    }

    [Fact]
    public async Task Data_date_time_payloads_serialize_in_the_invariant_fffZ_instant_format()
    {
        // Arrange — data payloads (e.g. the weather report's observedAt and
        // hourly times) must render instants in the SAME fixed shape as
        // meta.timestamp: the default System.Text.Json DateTime writer emits
        // a round-trippable form that drops the fraction entirely when the
        // milliseconds happen to be zero, which the standard's fixed
        // yyyy-MM-ddTHH:mm:ss.fffZ shape forbids.
        var (context, _) = Capture();
        var payload = new
        {
            observedAt = new DateTime(2026, 1, 2, 3, 4, 5, 0, DateTimeKind.Utc),
            withFraction = (DateTime?)new DateTime(2026, 1, 2, 3, 4, 5, 123, DateTimeKind.Utc),
            absent = (DateTime?)null,
        };

        // Act
        var document = await ExecuteAsync(Results.Extensions.OkEnvelope(payload), context);

        // Assert
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("observedAt").GetString().Should().Be("2026-01-02T03:04:05.000Z");
        data.GetProperty("withFraction").GetString().Should().Be("2026-01-02T03:04:05.123Z");
        data.GetProperty("absent").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void Timestamp_format_keeps_three_fractional_digits_even_when_they_are_zero()
    {
        // Arrange — a zero-millisecond instant: the default System.Text.Json
        // DateTime writer would emit "2026-01-02T03:04:05Z" (fraction dropped),
        // which violates the standard's fixed .fffZ shape.
        var zeroMillis = new DateTime(2026, 1, 2, 3, 4, 5, 0, DateTimeKind.Utc);

        // Act
        var formatted = EnvelopeMeta.FormatTimestamp(zeroMillis);

        // Assert
        formatted.Should().Be("2026-01-02T03:04:05.000Z");
        formatted.Should().MatchRegex(TimestampPattern);

        // A non-zero millisecond keeps all three digits too.
        var someMillis = new DateTime(2026, 1, 2, 3, 4, 5, 123, DateTimeKind.Utc);
        EnvelopeMeta.FormatTimestamp(someMillis).Should().Be("2026-01-02T03:04:05.123Z");
    }

    [Fact]
    public void Timestamp_formatter_treats_unspecified_kind_as_utc_like_the_write_side()
    {
        // Arrange — kindless values follow the project-wide UTC contract (the
        // same one PortalDbContext.NormalizeOnWrite applies on the write side):
        // treated AS UTC, no wall-clock shift. (Before this was aligned, the
        // formatter passed Unspecified to ToUniversalTime, which treats it as
        // LOCAL and shifts the value by the machine's offset.)
        var unspecified = new DateTime(2026, 1, 2, 3, 4, 5, 0, DateTimeKind.Unspecified);

        // Act
        var formatted = EnvelopeMeta.FormatTimestamp(unspecified);

        // Assert — the same wall clock, marked and emitted as UTC.
        formatted.Should().Be("2026-01-02T03:04:05.000Z");
        formatted.Should().MatchRegex(TimestampPattern);
    }

    [Fact]
    public void RequestId_falls_back_to_a_generated_req_guid_when_no_trace_identifier_is_available()
    {
        // Act + Assert — null and blank both count as "unavailable"; the
        // minted id is always a "req_"-prefixed 32-hex GUID. The mint goes
        // through NormalizeRequestId, the one place that decides ids.
        var fromNull = EnvelopeMeta.ForRequest(EnvelopeMeta.NormalizeRequestId(null)).RequestId;
        var fromBlank = EnvelopeMeta.ForRequest(EnvelopeMeta.NormalizeRequestId("   ")).RequestId;
        fromNull.Should().MatchRegex("^req_[0-9a-f]{32}$");
        fromBlank.Should().MatchRegex("^req_[0-9a-f]{32}$");
    }

    private static (HttpContext Context, MemoryStream Body) Capture()
    {
        var body = new MemoryStream();
        var context = new DefaultHttpContext { Response = { Body = body } };
        return (context, body);
    }

    private static async Task<JsonDocument> ExecuteAsync(IResult result, HttpContext context)
    {
        await result.ExecuteAsync(context);
        context.Response.Body.Position = 0;
        return await JsonDocument.ParseAsync(context.Response.Body);
    }
}

/// <summary>
/// GlobalErrorMiddleware contract: an unhandled exception becomes a 500 error
/// envelope carrying only the safe customer message; the full exception goes
/// to the log with the requestId and never reaches the response body.
/// </summary>
public class GlobalErrorMiddlewareTests
{
    [Fact]
    public async Task Unhandled_exception_returns_500_envelope_with_only_the_safe_message()
    {
        // Arrange — a leak canary: if any part of the exception (its message,
        // its type name, or a stack-trace marker) reached the body, one of the
        // NotContain assertions below fails loudly.
        var leak = new InvalidOperationException("SECRET-DB-PASSWORD");
        var (context, body) = Capture();
        context.TraceIdentifier = "req_test-123";
        var middleware = new GlobalErrorMiddleware(
            _ => Task.FromException(leak),
            NullLogger<GlobalErrorMiddleware>.Instance);

        // Act
        await middleware.InvokeAsync(context);

        // Assert — envelope shape.
        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.ContentType.Should().Be("application/json; charset=utf-8");

        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("INTERNAL_ERROR");
        error.GetProperty("message").GetString()
            .Should().Be("Something went wrong on our end. We're working to fix it.");
        error.TryGetProperty("details", out _).Should().BeFalse();

        var meta = document.RootElement.GetProperty("meta");
        meta.GetProperty("requestId").GetString().Should().Be("req_test-123");
        meta.GetProperty("version").GetString().Should().Be("v1");
        meta.GetProperty("timestamp").GetString()!.Should().MatchRegex(EnvelopeTests.TimestampPattern);

        // Assert — nothing leaks.
        var raw = Encoding.UTF8.GetString(body.ToArray());
        raw.Should().NotContain("SECRET-DB-PASSWORD");
        raw.Should().NotContain("InvalidOperationException");
        raw.Should().NotContain("at Portal.Api");
    }

    [Fact]
    public async Task Unhandled_exception_is_logged_in_full_with_the_request_id_at_error_level()
    {
        // Arrange — a capturing logger spy records exactly what the middleware
        // hands to ILogger, through the real formatter.
        var exception = new InvalidOperationException("SECRET-DB-PASSWORD");
        var logger = new CapturingLogger();
        var (context, _) = Capture();
        context.TraceIdentifier = "req_test-123";
        var middleware = new GlobalErrorMiddleware(_ => Task.FromException(exception), logger);

        // Act
        await middleware.InvokeAsync(context);

        // Assert — the ORIGINAL exception instance is logged at Error level,
        // and the rendered message carries the requestId for correlation.
        logger.Level.Should().Be(LogLevel.Error);
        logger.RenderedMessage.Should().Contain("req_test-123");
        logger.CapturedException.Should().BeSameAs(exception);
    }

    [Fact]
    public async Task Pipeline_passes_through_untouched_when_no_exception_is_thrown()
    {
        // Arrange — no endpoint exists yet, so the middleware must leave the
        // default 200/empty response alone (framework 404s stay plain).
        var (context, _) = Capture();
        var nextCalled = false;
        var middleware = new GlobalErrorMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<GlobalErrorMiddleware>.Instance);

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        nextCalled.Should().BeTrue();
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task Aborted_request_is_logged_at_debug_and_propagates_without_an_error_envelope()
    {
        // Arrange — the client is already gone (RequestAborted canceled). Any
        // late failure is a symptom of the disconnect, not an app error: it
        // must not be logged as an unhandled 500 nor answered with an
        // envelope nobody will read.
        var leak = new InvalidOperationException("SECRET-DB-PASSWORD");
        var (context, body) = Capture();
        context.TraceIdentifier = "req_test-123";
        context.RequestAborted = new CancellationToken(canceled: true);
        var logger = new CapturingLogger();
        var middleware = new GlobalErrorMiddleware(_ => Task.FromException(leak), logger);

        // Act
        var act = () => middleware.InvokeAsync(context);

        // Assert — the exception propagates for the server to handle, nothing
        // is written, and the log stays at Debug.
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("SECRET-DB-PASSWORD");
        body.Length.Should().Be(0);
        logger.Level.Should().Be(LogLevel.Debug);
        logger.RenderedMessage.Should().Contain("req_test-123");
        logger.CapturedException.Should().BeSameAs(leak);
    }

    [Fact]
    public async Task Cancellation_bound_to_the_request_token_propagates_without_an_error_envelope()
    {
        // Arrange — the request is not aborted YET, but the exception is an
        // OperationCanceledException bound to the request's own abort token
        // (downstream code honoring RequestAborted). Same carve-out as an
        // already-aborted request. (TaskCanceledException derives from
        // OperationCanceledException, so it is covered by the same check.)
        using var cts = new CancellationTokenSource();
        var (context, body) = Capture();
        context.RequestAborted = cts.Token;
        var logger = new CapturingLogger();
        var middleware = new GlobalErrorMiddleware(
            _ => throw new OperationCanceledException(cts.Token),
            logger);

        // Act
        var act = () => middleware.InvokeAsync(context);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        body.Length.Should().Be(0);
        logger.Level.Should().Be(LogLevel.Debug);
    }

    [Fact]
    public async Task Cancellation_from_another_source_is_still_an_unexpected_500_error()
    {
        // Arrange — an OperationCanceledException tied to some OTHER token
        // (e.g. an endpoint's internal timeout) is NOT a client disconnect:
        // it stays an unexpected exception and becomes the safe 500 envelope.
        using var requestCts = new CancellationTokenSource();
        using var foreignCts = new CancellationTokenSource();
        var (context, body) = Capture();
        context.TraceIdentifier = "req_test-123";
        context.RequestAborted = requestCts.Token;
        var logger = new CapturingLogger();
        var middleware = new GlobalErrorMiddleware(
            _ => throw new OperationCanceledException(foreignCts.Token),
            logger);

        // Act — must NOT propagate; the middleware answers instead.
        await middleware.InvokeAsync(context);

        // Assert
        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        document.RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("INTERNAL_ERROR");
        logger.Level.Should().Be(LogLevel.Error);
    }

    [Fact]
    public async Task Exception_after_the_response_started_propagates_without_writing_an_envelope()
    {
        // Arrange — a response that already started cannot take an envelope.
        // DefaultHttpContext.Response.StartAsync() does not set HasStarted,
        // so the started state is injected with a one-property feature stub.
        var leak = new InvalidOperationException("SECRET-DB-PASSWORD");
        var (context, body) = Capture();
        context.TraceIdentifier = "req_test-123";
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        var logger = new CapturingLogger();
        var middleware = new GlobalErrorMiddleware(_ => Task.FromException(leak), logger);

        // Act
        var act = () => middleware.InvokeAsync(context);

        // Assert — original exception propagates; no envelope bytes appear;
        // the failure was still logged in full at Error level before the rethrow.
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("SECRET-DB-PASSWORD");
        body.Length.Should().Be(0);
        logger.Level.Should().Be(LogLevel.Error);
        logger.CapturedException.Should().BeSameAs(leak);
    }

    [Fact]
    public async Task Buffered_garbage_is_discarded_so_the_envelope_is_the_whole_body()
    {
        // Arrange — a failing stage wrote buffered (unflushed) bytes before
        // throwing; the middleware must reset the body so the envelope is the
        // entire response, not appended junk.
        var (context, body) = Capture();
        context.TraceIdentifier = "req_test-123";
        var junk = Encoding.ASCII.GetBytes("GARBAGE-UNFLUSHED-BYTES");
        context.Response.Body.Write(junk, 0, junk.Length);
        var middleware = new GlobalErrorMiddleware(
            _ => throw new InvalidOperationException("SECRET-DB-PASSWORD"),
            NullLogger<GlobalErrorMiddleware>.Instance);

        // Act
        await middleware.InvokeAsync(context);

        // Assert — the body parses as an envelope from byte zero, with no
        // leftover garbage (Parse would fail on any leading junk anyway).
        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("INTERNAL_ERROR");
        error.GetProperty("message").GetString()
            .Should().Be("Something went wrong on our end. We're working to fix it.");

        var raw = Encoding.UTF8.GetString(body.ToArray());
        raw.Should().StartWith("{");
        raw.Should().NotContain("GARBAGE-UNFLUSHED-BYTES");
    }

    [Fact]
    public async Task Log_line_and_error_envelope_carry_the_same_request_id()
    {
        // Arrange — with no TraceIdentifier available the id is minted; the
        // mint must happen ONCE so the log line and the envelope carry the
        // same id (they used to normalize independently and diverge).
        var (context, body) = Capture();
        context.TraceIdentifier = "";
        var logger = new CapturingLogger();
        var middleware = new GlobalErrorMiddleware(
            _ => throw new InvalidOperationException("SECRET-DB-PASSWORD"),
            logger);

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        var loggedId = ExtractRequestId(logger.RenderedMessage!);
        var envelopeId = ExtractRequestId(ExtractEnvelopeRequestId(body));
        loggedId.Should().Be(envelopeId);
    }

    private static string ExtractEnvelopeRequestId(MemoryStream body)
    {
        body.Position = 0;
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("meta").GetProperty("requestId").GetString()!;
    }

    private static string ExtractRequestId(string text)
    {
        var match = Regex.Match(text, "req_[0-9a-f]{32}");
        match.Success.Should().BeTrue("a minted requestId 'req_<32 hex>' should appear in {0}", text);
        return match.Value;
    }

    private static (HttpContext Context, MemoryStream Body) Capture()
    {
        var body = new MemoryStream();
        var context = new DefaultHttpContext { Response = { Body = body } };
        return (context, body);
    }

    /// <summary>
    /// Minimal capturing logger spy: records the last log call exactly as the
    /// middleware made it, with the message rendered through the real
    /// formatter. (Moq's It.IsAnyType matchers cannot back a Callback, so a
    /// hand-rolled spy is the cleanest way to assert on ILogger calls.)
    /// </summary>
    private sealed class CapturingLogger : ILogger<GlobalErrorMiddleware>
    {
        public LogLevel Level { get; private set; }
        public string? RenderedMessage { get; private set; }
        public Exception? CapturedException { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Level = logLevel;
            RenderedMessage = formatter(state, exception);
            CapturedException = exception;
        }
    }
}

/// <summary>
/// One-property response feature stub marking the response as started —
/// the only member the middleware and the auth-envelope events read on this
/// path. Shared with the auth-envelope events tests (which pin the
/// HasStarted guard); lives at namespace scope so both test classes use it.
/// </summary>
internal sealed class StartedResponseFeature : IHttpResponseFeature
{
    public bool HasStarted => true;

    public Stream Body
    {
        get => throw new NotSupportedException("Nothing may write after HasStarted.");
        set => throw new NotSupportedException();
    }

    public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();

    public int StatusCode { get; set; }

    public string? ReasonPhrase { get; set; }

    public void OnStarting(Func<object, Task> callback, object state) =>
        throw new NotSupportedException("OnStarting is unavailable once the response has started.");

    public void OnCompleted(Func<object, Task> callback, object state) =>
        throw new NotSupportedException();
}
