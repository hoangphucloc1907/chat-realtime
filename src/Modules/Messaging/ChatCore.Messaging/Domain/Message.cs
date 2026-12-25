namespace ChatCore.Messaging.Domain;

/// <summary>A block of plain text; never HTML (FR-040).</summary>
internal sealed record TextBlock(string Type, string Text)
{
    public const string TypeName = "text";
}

/// <summary>A stored message. Its <paramref name="Seq"/> never changes and is never reused (ADR-0007).</summary>
internal sealed record Message(
    Guid Id,
    Guid ConversationId,
    long Seq,
    Guid SenderId,
    Guid ClientMsgId,
    string Type,
    IReadOnlyList<TextBlock> Content,
    string Fallback,
    DateTimeOffset CreatedAt);
