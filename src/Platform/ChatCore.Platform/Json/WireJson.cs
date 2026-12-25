using System.Text.Encodings.Web;
using System.Text.Json;

namespace ChatCore.Platform.Json;

/// <summary>JSON as it appears in the REST API, in WebSocket frames and in events (CG-22).</summary>
public static class WireJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>Unknown fields are ignored on purpose (ADR-0016); duplicate names are an error.</summary>
    public static void Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.AllowDuplicateProperties = false;
        // The output is application/json, never embedded in HTML, so Vietnamese text and emoji stay as they are.
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
    }

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(options);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
