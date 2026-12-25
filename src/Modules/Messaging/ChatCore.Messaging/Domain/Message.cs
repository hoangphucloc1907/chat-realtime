using System.Text.Json;

namespace ChatCore.Messaging.Domain;

/// <summary>
/// A stored message. Its <paramref name="Seq"/> never changes and is never reused (ADR-0007). Content and fallback are
/// null when it was recalled.
/// </summary>
internal sealed record Message(
    Guid Id,
    Guid ConversationId,
    long Seq,
    long ModSeq,
    Guid SenderId,
    Guid? ClientMsgId,
    string Type,
    JsonElement? Content,
    string? Fallback,
    JsonElement Metadata,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    DateTimeOffset? DeletedAt);
