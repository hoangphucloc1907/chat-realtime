using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application.Ports;

/// <summary>A message that has passed the hooks and has no seq yet.</summary>
internal sealed record NewMessage(Guid Id, Guid WorkspaceId, Guid SenderId, MessageDraft Draft);

/// <summary>
/// <paramref name="Created"/> is false when this client_msg_id had been stored before (ADR-0008).
/// <paramref name="MembershipVersion"/> was read under the lock with which the seq was allocated.
/// </summary>
internal sealed record StoredMessage(Message Message, bool Created, long? MembershipVersion = null);

/// <summary>What a current or former member may read, and the head of the conversation.</summary>
internal sealed record Membership(
    long JoinedAtSeq, long? LeftAtSeq, long LastSeq, long LastModSeq, long MembershipVersion)
{
    public ReadWindow Window => new(JoinedAtSeq, Math.Min(LeftAtSeq ?? long.MaxValue, LastSeq));
}

/// <summary>Port MessageStore (extensibility §1): stores messages and allocates seq.</summary>
internal interface IMessageStore
{
    /// <summary>
    /// Allocates the next seq and stores the message in one transaction; when this returns, the message is durable.
    /// Null when the conversation does not exist or the sender may not write to it.
    /// </summary>
    Task<StoredMessage?> AppendAsync(NewMessage message, CancellationToken cancellationToken);

    /// <summary>The message this sender stored with this client_msg_id, or null.</summary>
    Task<Message?> FindAsync(
        Guid conversationId, Guid workspaceId, Guid senderId, Guid clientMsgId, CancellationToken cancellationToken);

    /// <summary>
    /// Null when the user never was a member, the conversation is in another workspace, or it is archived: nobody has
    /// access to a group without members (BR-007).
    /// </summary>
    Task<Membership?> FindMembershipAsync(
        Guid conversationId, Guid workspaceId, Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// The messages from <paramref name="firstSeq"/> to <paramref name="lastSeq"/>, in this order. Does not check who may
    /// read them.
    /// </summary>
    Task<IReadOnlyList<Message>> ReadAsync(
        Guid conversationId, long firstSeq, long lastSeq, CancellationToken cancellationToken);

    /// <summary>
    /// The current state of the messages in the read window of <paramref name="readerId"/> that were changed after
    /// <paramref name="afterModSeq"/>, in the order of mod_seq (ADR-0007 §5). Window and changes are of the same moment, or
    /// a change to a message that was just sent could be left out for ever.
    /// </summary>
    Task<IReadOnlyList<Message>> ReadChangesAsync(
        Guid conversationId, Guid readerId, long afterModSeq, int limit, CancellationToken cancellationToken);
}
