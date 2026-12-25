using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace ChatCore.Platform.Telemetry;

/// <summary>
/// One JSON object per line with the fields of observability §5; structured values only when <see cref="LogFields"/> allows.
/// </summary>
internal sealed class JsonLogFormatter(ServiceIdentity service, TimeProvider time) : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "chatcore-json";

    // The output is read by log tools, not embedded in HTML, so Vietnamese text can stay readable.
    private static readonly JsonWriterOptions _writerOptions =
        new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public override void Write<TState>(
        in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = LogFields.Render(
            logEntry.Category,
            logEntry.Formatter(logEntry.State, logEntry.Exception),
            logEntry.State as IEnumerable<KeyValuePair<string, object?>>);
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var json = new Utf8JsonWriter(buffer, _writerOptions))
        {
            json.WriteStartObject();
            json.WriteString("timestamp", time.GetUtcNow().UtcDateTime);
            json.WriteString("level", logEntry.LogLevel.ToString());
            json.WriteString("message", message);
            json.WriteString("category", logEntry.Category);
            json.WriteString("service.name", service.Name);
            json.WriteString("service.version", service.Version);
            if (Activity.Current is { } activity)
            {
                json.WriteString("trace_id", activity.TraceId.ToHexString());
                json.WriteString("span_id", activity.SpanId.ToHexString());
            }

            var fields = new Dictionary<string, string?>();
            scopeProvider?.ForEachScope(static (scope, target) => Collect(scope, target), fields);
            Collect(logEntry.State, fields);
            foreach (var (name, value) in fields)
            {
                json.WriteString(name, value);
            }

            if (logEntry.Exception is not null)
            {
                json.WriteString("exception", LogFields.MaskUrls(logEntry.Exception.ToString()));
            }

            json.WriteEndObject();
        }

        textWriter.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    private static void Collect(object? values, Dictionary<string, string?> fields)
    {
        if (values is not IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            return;
        }

        foreach (var (key, value) in pairs)
        {
            if (LogFields.Allowed.TryGetValue(key, out var name))
            {
                fields[name] = value?.ToString();
            }
        }
    }
}
