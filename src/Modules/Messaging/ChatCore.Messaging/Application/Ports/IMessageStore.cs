using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application.Ports;

/// <summary>A validated message that has no seq yet.</summary>
internal sealed record NewMessage(
    Guid Id,
    Guid ConversationId,
    Guid WorkspaceId,
    Guid SenderId,
    Guid ClientMsgId,
    string Type,
    IReadOnlyList<TextBlock> Content,
    string Fallback);

/// <summary><paramref name="Created"/> is false when this client_msg_id had been stored before (ADR-0008).</summary>
internal sealed record StoredMessage(Message Message, bool Created);

/// <summary>Port MessageStore (extensibility §1): stores messages and allocates seq.</summary>
internal interface IMessageStore
{
    /// <summary>
    /// Allocates the next seq and stores the message in one transaction; when this returns, the message is durable.
    /// Null when the conversation does not exist or the sender may not write to it.
    /// </summary>
    Task<StoredMessage?> AppendAsync(NewMessage message, CancellationToken cancellationToken);

    /// <summary>The members whose read window contains the message.</summary>
    Task<IReadOnlyList<Guid>> ListRecipientsAsync(Guid conversationId, long seq, CancellationToken cancellationToken);
}
