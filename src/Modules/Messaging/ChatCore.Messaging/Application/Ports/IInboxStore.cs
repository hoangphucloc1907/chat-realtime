using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application.Ports;

internal enum InboxFilter
{
    Main,
    Archived,
    Requests,
}

/// <summary>Where a page ends; the next one begins after it.</summary>
internal readonly record struct InboxPosition(bool IsPinned, DateTimeOffset Activity, Guid ConversationId);

/// <summary>
/// A conversation as one member sees it. For a former member, name and picture are those of the removal; the other values
/// of the conversation are the current ones, which only <see cref="ReadInboxHandler"/> may turn into an answer. PeerId is
/// the other person of a 1-1 conversation, and null in a group.
/// </summary>
internal sealed record InboxEntry(
    Guid Id,
    string Kind,
    string? Title,
    Guid? AvatarAttachmentId,
    string Status,
    int MemberCount,
    long LastSeq,
    long LastModSeq,
    long MembershipVersion,
    string Role,
    string MemberType,
    long JoinedAtSeq,
    long? LeftAtSeq,
    long LastReadSeq,
    long LastDeliveredSeq,
    DateTime? MutedUntil,
    DateTime? PinnedAt,
    DateTime? ArchivedAt,
    string RequestState,
    InboxPosition Position,
    Message? LastMessage,
    Guid? PeerId = null,
    long SettingsVersion = 0);

internal interface IInboxStore
{
    /// <summary>
    /// Up to <paramref name="limit"/> conversations of the user after <paramref name="after"/>: the pinned ones first,
    /// then by latest activity. One query, whatever the limit is (FM-08).
    /// </summary>
    Task<IReadOnlyList<InboxEntry>> ReadAsync(
        Guid workspaceId,
        Guid userId,
        InboxFilter filter,
        InboxPosition? after,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// One conversation as each of these current or former members sees it, whatever list it is in. Without those who
    /// never were a member.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, InboxEntry>> FindAsync(
        Guid conversationId, IReadOnlyList<Guid> userIds, CancellationToken cancellationToken);
}
