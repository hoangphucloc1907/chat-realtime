using System.Globalization;
using System.Text.RegularExpressions;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace ChatCore.Platform.Telemetry;

/// <summary>
/// The structured values a log may carry (observability §5). Everything else is dropped, so a new log parameter cannot
/// leak personal data unnoticed (NFR-030).
/// </summary>
internal static partial class LogFields
{
    // Log parameter (PascalCase in message templates) -> field name on stdout.
    public static readonly IReadOnlyDictionary<string, string> Allowed =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["RequestId"] = "request_id",
            ["UserId"] = "user_id",
            ["SessionId"] = "session_id",
            ["ConversationId"] = "conversation_id",
            ["GatewayId"] = "gateway_id",
            ["ConnectionId"] = "connection_id",
            ["EventId"] = "event_id",
            ["Consumer"] = "consumer",
            ["EventStream"] = "event_stream",
            ["LostEvents"] = "lost_events",
            ["Hook"] = "hook",
            ["Attempt"] = "attempt",
            ["AttachmentId"] = "attachment_id",
            ["ExitCode"] = "exit_code",
            ["ProcessingResult"] = "processing_result", // "ready" or a reason of RejectReason.
            ["PushService"] = "push_service", // An entry of Push__AllowedHosts, never an address.
            ["ErrorType"] = "error_type",
            ["StackTrace"] = "stack_trace",
        };

    /// <summary>The name under which the logging framework passes the message template.</summary>
    public const string Template = "{OriginalFormat}";

    /// <summary>
    /// The message text. In our own logs a value that is not allowed stays a placeholder, because the rendered text would
    /// carry it past the allowlist. Framework messages contain no user data at the levels in appsettings.json; at a lower
    /// one they contain URLs, see <see cref="MaskUrls"/>.
    /// </summary>
    public static string Render(
        string category, string message, IEnumerable<KeyValuePair<string, object?>>? values)
    {
        if (values is null || !category.StartsWith("ChatCore.", StringComparison.Ordinal))
        {
            return MaskUrls(message);
        }

        var byName = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            byName[name] = value;
        }

        return byName.TryGetValue(Template, out var template) && template is string text
            ? Placeholder().Replace(text, match =>
                Allowed.ContainsKey(match.Groups["name"].Value)
                && byName.TryGetValue(match.Groups["name"].Value, out var value)
                    ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "(null)"
                    : match.Value)
            : message;
    }

    /// <summary>
    /// Without the query of any URL: the one of the WebSocket has the ticket (ADR-0013 §6). The whole query, because names
    /// in it can be spelled in several ways.
    /// </summary>
    public static string MaskUrls(string text) => UrlQuery().Replace(text, "${start}***");

    [GeneratedRegex(@"(?<start>\b(?:https?|wss?)://[^\s?]*\?|\bticket=)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlQuery();

    [GeneratedRegex(@"\{(?<name>\w+)[^{}]*\}")]
    private static partial Regex Placeholder();
}

/// <summary>Stands for an exception whose text contained the query of a URL; the text begins with the original type.</summary>
internal sealed class MaskedException(string message, string text) : Exception(message)
{
    public override string ToString() => text;
}

/// <summary>Applies the same allowlist to the logs sent over OTLP.</summary>
internal sealed class LogFieldFilter : BaseProcessor<LogRecord>
{
    public override void OnEnd(LogRecord data)
    {
        if (data.FormattedMessage is not null)
        {
            data.FormattedMessage = LogFields.Render(data.CategoryName ?? "", data.FormattedMessage, data.Attributes);
        }

        // The exporter sends the text of the exception; Kestrel, for example, quotes the address of a broken request.
        if (data.Exception is { } exception && exception.ToString() is var text && LogFields.MaskUrls(text) is var masked
            && masked != text)
        {
            data.Exception = new MaskedException(LogFields.MaskUrls(exception.Message), masked);
        }

        data.Attributes = data.Attributes?
            .Where(attribute => attribute.Key == LogFields.Template || LogFields.Allowed.ContainsKey(attribute.Key))
            .ToList();
    }
}
