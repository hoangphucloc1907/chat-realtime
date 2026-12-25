using System.Text.Json;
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

/// <summary>A conversation as one member sees it.</summary>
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
    Message? LastMessage);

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
}

/// <summary>
/// Finished pages for two seconds, against many reconnecting clients at once (ADR-0009 §7). Never fails: without the
/// cache every page is read from the store.
/// </summary>
internal interface IInboxCache
{
    Task<JsonElement?> FindAsync(Guid userId, string page, CancellationToken cancellationToken);

    void Store(Guid userId, string page, JsonElement content);
}
