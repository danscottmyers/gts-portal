using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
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
        context.Response.ContentType.Should().StartWith("application/json");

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
        context.Response.ContentType.Should().StartWith("application/json");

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
    public void RequestId_falls_back_to_a_generated_req_guid_when_no_trace_identifier_is_available()
    {
        // Act + Assert — null and blank both count as "unavailable"; the
        // generated id is always a "req_"-prefixed 32-hex GUID.
        EnvelopeMeta.ForRequest(null).RequestId.Should().MatchRegex("^req_[0-9a-f]{32}$");
        EnvelopeMeta.ForRequest("   ").RequestId.Should().MatchRegex("^req_[0-9a-f]{32}$");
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
        context.Response.ContentType.Should().StartWith("application/json");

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
