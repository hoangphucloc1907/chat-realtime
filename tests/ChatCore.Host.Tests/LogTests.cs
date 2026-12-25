using System.Diagnostics;
using System.Text.Json;
using ChatCore.Platform.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Logs;

namespace ChatCore.Host.Tests;

/// <summary>Log lines have the fields of observability §5 and nothing that is not on the allowlist (NFR-030).</summary>
public sealed class LogTests
{
    private static readonly KeyValuePair<string, object?>[] _values =
    [
        new("ConversationId", "c-1"),
        new("Email", "someone@example.org"),
        new("{OriginalFormat}", "Sent to {ConversationId}"),
    ];

    [Fact]
    public void Line_is_one_JSON_object_with_the_mandatory_fields()
    {
        using var activity = new Activity("test").Start();
        var scopes = new LoggerExternalScopeProvider();
        using var scope = scopes.Push(new Dictionary<string, object?> { ["RequestId"] = "r-1" });

        var line = Format(scopes);

        Assert.Equal(line.TrimEnd().Length, line.TrimEnd().ReplaceLineEndings("").Length);
        var json = JsonDocument.Parse(line).RootElement;
        Assert.EndsWith("Z", json.GetProperty("timestamp").GetString(), StringComparison.Ordinal);
        Assert.Equal("Warning", json.GetProperty("level").GetString());
        Assert.Equal("first\nsecond", json.GetProperty("message").GetString());
        Assert.Equal("api", json.GetProperty("service.name").GetString());
        Assert.Equal("1.0.0", json.GetProperty("service.version").GetString());
        Assert.Equal(activity.TraceId.ToHexString(), json.GetProperty("trace_id").GetString());
        Assert.Equal(activity.SpanId.ToHexString(), json.GetProperty("span_id").GetString());
        Assert.Equal("r-1", json.GetProperty("request_id").GetString());
        Assert.Equal("c-1", json.GetProperty("conversation_id").GetString());
    }

    [Fact]
    public void Field_that_is_not_allowed_is_left_out_of_stdout()
    {
        Assert.DoesNotContain("someone@example.org", Format(null), StringComparison.Ordinal);
    }

    [Fact]
    public void Field_that_is_not_allowed_is_left_out_of_the_export()
    {
        var exported = new List<LogRecord>();
        using var factory = LoggerFactory.Create(logging => logging.AddOpenTelemetry(options => options
            .AddProcessor(new LogFieldFilter())
            .AddInMemoryExporter(exported)));

        factory.CreateLogger("test").Log(LogLevel.Information, 0, _values, null, (_, _) => "Sent");

        var names = Assert.Single(exported).Attributes!.Select(attribute => attribute.Key);
        Assert.Equal(["ConversationId", "{OriginalFormat}"], names);
    }

    private static string Format(IExternalScopeProvider? scopes)
    {
        using var writer = new StringWriter();
        var formatter = new JsonLogFormatter(new ServiceIdentity("api", "1.0.0"), TimeProvider.System);
        formatter.Write(
            new LogEntry<KeyValuePair<string, object?>[]>(
                LogLevel.Warning, "category", 0, _values, null, (_, _) => "first\nsecond"),
            scopes,
            writer);
        return writer.ToString();
    }

    [Theory]
    [InlineData("Request starting HTTP/1.1 GET http://h/rt/v1?ticket=SECRET-1_a - - -")]
    [InlineData("Request starting HTTP/1.1 GET http://h/rt/v1?a=b&Ticket=SECRET-1_a&c=d - - -")]
    [InlineData("Request starting HTTP/1.1 GET http://h/rt/v1?%74icket=SECRET-1_a&c=d - - -")]
    public void Ticket_in_a_URL_is_masked_also_in_logs_of_the_framework(string message)
    {
        var exported = new List<LogRecord>();
        using var factory = LoggerFactory.Create(logging => logging.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = true;
            options.AddProcessor(new LogFieldFilter()).AddInMemoryExporter(exported);
        }));
        const string Category = "Microsoft.AspNetCore.Hosting.Diagnostics";
        var error = new InvalidOperationException(message);
        factory.CreateLogger(Category).Log(LogLevel.Information, 0, _values, error, (_, _) => message);
        using var output = new StringWriter();
        new JsonLogFormatter(new ServiceIdentity("gateway", "1.0.0"), TimeProvider.System).Write(
            new LogEntry<KeyValuePair<string, object?>[]>(
                LogLevel.Information, Category, 0, _values, new InvalidOperationException(message), (_, _) => message),
            null,
            output);

        // The exporter sends the type, the message and the text of the exception.
        var record = Assert.Single(exported);
        Assert.Contains("InvalidOperationException", record.Exception!.ToString(), StringComparison.Ordinal);
        foreach (var text in new[]
        {
            record.FormattedMessage!, record.Exception!.Message, record.Exception.ToString(), output.ToString(),
        })
        {
            Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
            Assert.Contains("Request starting HTTP/1.1 GET http://h/rt/v1?", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Value_that_is_not_allowed_is_left_out_of_the_message_of_our_own_logs()
    {
        var exported = new List<LogRecord>();
        using var output = new StringWriter();
        using var factory = LoggerFactory.Create(logging => logging.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = true;
            options.AddProcessor(new LogFieldFilter()).AddInMemoryExporter(exported);
        }));
#pragma warning disable CA1848, CA1873, CA2254 // The template is the subject of the test.
        factory.CreateLogger("ChatCore.Test").LogInformation(
            "Mail to {Email} about {ConversationId}", "someone@example.org", "c-1");
#pragma warning restore CA1848, CA1873, CA2254

        Assert.Equal("Mail to {Email} about c-1", Assert.Single(exported).FormattedMessage);

        KeyValuePair<string, object?>[] state =
        [
            new("Email", "someone@example.org"),
            new("ConversationId", "c-1"),
            new("{OriginalFormat}", "Mail to {Email} about {ConversationId}"),
        ];
        var formatter = new JsonLogFormatter(new ServiceIdentity("api", "1.0.0"), TimeProvider.System);
        formatter.Write(
            new LogEntry<KeyValuePair<string, object?>[]>(
                LogLevel.Information, "ChatCore.Test", 0, state, null, (_, _) => "Mail to someone@example.org about c-1"),
            null,
            output);

        Assert.Contains("Mail to {Email} about c-1", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("someone@example.org", output.ToString(), StringComparison.Ordinal);
    }
}
