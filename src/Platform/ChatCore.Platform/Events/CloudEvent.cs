using System.Text.Json.Serialization;

namespace ChatCore.Platform.Events;

/// <summary>The CloudEvents 1.0 envelope of a domain event (events-catalog §1).</summary>
// The attribute names come from the CloudEvents specification, which has no separators, so they are spelled out here.
public sealed record CloudEvent<TData>
{
    [JsonPropertyName("specversion")]
    public required string SpecVersion { get; init; }

    /// <summary>The ID of the outbox row; consumers recognise a repeated event by it.</summary>
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }

    [JsonPropertyName("type")]
    public required string Type { get; init; }

    /// <summary>The ID of the aggregate.</summary>
    [JsonPropertyName("subject")]
    public required Guid Subject { get; init; }

    [JsonPropertyName("time")]
    public required DateTime Time { get; init; }

    [JsonPropertyName("datacontenttype")]
    public required string DataContentType { get; init; }

    [JsonPropertyName("dataschema")]
    public required string DataSchema { get; init; }

    [JsonPropertyName("workspaceid")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WorkspaceId { get; init; }

    [JsonPropertyName("traceparent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceParent { get; init; }

    [JsonPropertyName("data")]
    public required TData Data { get; init; }
}
