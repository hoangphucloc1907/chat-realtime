using System.Text.Json;

namespace ChatCore.Messaging.Contracts;

/// <summary>A person in a conversation.</summary>
/// <param name="UserId">The person.</param>
/// <param name="ConversationId">The conversation.</param>
/// <param name="AfterSeq">Up to here its messages do not matter any more.</param>
/// <param name="Before">Divides the others: <see cref="UnreadState.LastBefore"/> and <see cref="UnreadState.FirstAfter"/>.</param>
public readonly record struct UnreadQuestion(Guid UserId, Guid ConversationId, long AfterSeq, DateTimeOffset Before);

/// <summary>Carries message content: never log it (NFR-030).</summary>
public sealed record UnreadMessage(
    long Seq, Guid SenderId, string Type, JsonElement Content, string Fallback, DateTimeOffset CreatedAt)
{
    public override string ToString() => $"{nameof(UnreadMessage)} {Seq}";
}

/// <param name="WorkspaceId">Of the conversation.</param>
/// <param name="IsGroup">Or a 1-1.</param>
/// <param name="Title">Of a group.</param>
/// <param name="IsMuted">Now, by the person.</param>
/// <param name="UnreadCount">As in the list of conversations (BR-013).</param>
/// <param name="Newest">The newest recent message that the person has not read; null when there is none.</param>
/// <param name="LastBefore">The largest seq among them that was sent before the moment asked for; 0 when there is none.</param>
/// <param name="FirstAfter">When the first of them after that moment was sent.</param>
/// <param name="Count">How many of them there are, at most 300.</param>
public sealed record UnreadState(
    Guid WorkspaceId,
    bool IsGroup,
    string? Title,
    bool IsMuted,
    long UnreadCount,
    UnreadMessage? Newest,
    long LastBefore,
    DateTimeOffset? FirstAfter,
    int Count);

/// <summary>What people have not read, for notifications (BR-020). For the worker role.</summary>
public interface IUnreadMessages
{
    /// <summary>
    /// For each question what is stored now. Missing: whoever is no member any more, or has not accepted the conversation
    /// (BR-019). Counts only messages of others that were written by somebody: no events such as "has left the group", none
    /// that was recalled, none sent before <paramref name="since"/>.
    /// </summary>
    Task<IReadOnlyDictionary<(Guid UserId, Guid ConversationId), UnreadState>> FindAsync(
        IReadOnlyCollection<UnreadQuestion> questions,
        DateTimeOffset since,
        CancellationToken cancellationToken);
}
