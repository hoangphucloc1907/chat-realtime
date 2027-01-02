using System.Buffers.Binary;
using System.Text.Json.Serialization;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Data;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Paging;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

internal sealed record ReadInboxQuery(Caller Reader, string? Cursor, int? Limit, string? Filter);

internal sealed record MyMembershipView(
    string Role,
    string MemberType,
    long JoinedAtSeq,
    long? LeftAtSeq,
    long LastReadSeq,
    long LastDeliveredSeq,
    long UnreadCount,
    object? MutedUntil,
    DateTime? PinnedAt,
    DateTime? ArchivedAt,
    string RequestState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long SettingsVersion);

/// <summary>ConversationSummary in conversation.schema.json. Without a member count for a former member (BR-008).</summary>
internal sealed record ConversationSummaryView(
    Guid Id,
    string Kind,
    string? Title,
    Guid? AvatarAttachmentId,
    UserPublic? Peer,
    string Status,
    HeadView Head,
    DateTime LastActivityAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MemberCount,
    MessageView? LastMessage,
    MyMembershipView Me);

/// <param name="Items">The conversations.</param>
/// <param name="NextCursor">Null on the last page.</param>
/// <param name="ServerTime">The page contains everything that was committed before this moment (ADR-0026).</param>
/// <param name="DataEpoch">For clients without a WebSocket.</param>
internal sealed record InboxPage(
    IReadOnlyList<ConversationSummaryView> Items, string? NextCursor, DateTime ServerTime, int DataEpoch);

/// <summary>The conversation list, and step 1 of a sync: which conversations have changed (FR-027, ADR-0009 §1).</summary>
internal sealed class ReadInboxHandler(
    IInboxStore store,
    IUserDirectory directory,
    IRateLimiter limiter,
    CursorProtector cursors,
    DataEpochSource epochs,
    TimeProvider time)
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 100;
    private const int PositionLength = 1 + sizeof(long) + 16;

    public async Task<Result<InboxPage>> HandleAsync(ReadInboxQuery query, CancellationToken cancellationToken)
    {
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SyncPerUser, query.Reader.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        if (query.Limit is < 1 or > MaxLimit)
        {
            return Failure.Invalid("/limit", "out_of_range", $"The limit is between 1 and {MaxLimit}.");
        }

        if (ParseFilter(query.Filter) is not { } filter)
        {
            return Failure.Invalid("/filter", "unknown", "The filter is main, archived or requests.");
        }

        var user = query.Reader.UserId;
        var context = $"inbox:{user}:{filter}";
        InboxPosition? after = null;
        if (query.Cursor is not null)
        {
            if (cursors.Read(context, query.Cursor) is not { Length: PositionLength } bytes)
            {
                return Failure.Invalid("/cursor", "invalid", "The cursor does not belong to this list.");
            }

            after = ReadPosition(bytes);
        }

        var limit = query.Limit ?? DefaultLimit;
        // Before the query: the page contains everything that was committed until then.
        var now = time.GetUtcNow();
        var entries = await store.ReadAsync(
            query.Reader.WorkspaceId, user, filter, after, limit + 1, cancellationToken);
        var items = entries.Take(limit).ToArray();
        // One query for the people of the whole page (FM-08).
        var people = await directory.FindAsync(
            query.Reader.WorkspaceId, [.. items.Select(entry => entry.PeerId).OfType<Guid>()], cancellationToken);
        return new InboxPage(
            [.. items.Select(entry => ToView(user, entry, people))],
            entries.Count > limit ? cursors.Protect(context, WritePosition(items[^1].Position)) : null,
            now.UtcDateTime,
            await epochs.GetAsync(cancellationToken));
    }

    private static InboxFilter? ParseFilter(string? filter) => filter switch
    {
        null or "main" => InboxFilter.Main,
        "archived" => InboxFilter.Archived,
        "requests" => InboxFilter.Requests,
        _ => null,
    };

    /// <param name="reader">Who sees it.</param>
    /// <param name="entry">The conversation.</param>
    /// <param name="people">With the other person of a 1-1 conversation; not needed for a group.</param>
    internal static ConversationSummaryView ToView(
        Guid reader, InboxEntry entry, IReadOnlyDictionary<Guid, DirectoryEntry>? people = null)
    {
        var window = new Domain.ReadWindow(entry.JoinedAtSeq, Math.Min(entry.LeftAtSeq ?? long.MaxValue, entry.LastSeq));
        var isMember = entry.LeftAtSeq is null;
        return new ConversationSummaryView(
            entry.Id,
            entry.Kind,
            entry.Title,
            entry.AvatarAttachmentId,
            FindPeer(entry, people),
            entry.Status,
            // A former member does not learn how the conversation goes on (BR-008). Zero means "not told" (OQ-029).
            new HeadView(window.LastSeq, isMember ? entry.LastModSeq : 0, isMember ? entry.MembershipVersion : 0),
            entry.Position.Activity.UtcDateTime,
            isMember ? entry.MemberCount : null,
            entry.LastMessage is null ? null : MessageView.For(reader, entry.LastMessage),
            new MyMembershipView(
                entry.Role,
                entry.MemberType,
                entry.JoinedAtSeq,
                entry.LeftAtSeq,
                entry.LastReadSeq,
                entry.LastDeliveredSeq,
                // BR-013, inside the read window: a subtraction, no counting.
                Math.Max(0, window.LastSeq - Math.Max(entry.LastReadSeq, window.JoinedAtSeq)),
                // Npgsql returns the largest DateTime for 'infinity', which means "until turned on again".
                entry.MutedUntil == DateTime.MaxValue ? "infinity" : entry.MutedUntil,
                entry.PinnedAt,
                entry.ArchivedAt,
                entry.RequestState,
                entry.SettingsVersion));
    }

    /// <summary>Somebody without an account any more looks like a deleted account, so a 1-1 always has a peer.</summary>
    private static UserPublic? FindPeer(InboxEntry entry, IReadOnlyDictionary<Guid, DirectoryEntry>? people) =>
        entry.PeerId is not { } peer ? null
        : people?.GetValueOrDefault(peer)?.User ?? UserPublic.DeletedUser(peer);

    private static byte[] WritePosition(InboxPosition position)
    {
        var bytes = new byte[PositionLength];
        bytes[0] = position.IsPinned ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(1), position.Activity.UtcTicks);
        position.ConversationId.TryWriteBytes(bytes.AsSpan(1 + sizeof(long)), bigEndian: true, out _);
        return bytes;
    }

    private static InboxPosition ReadPosition(ReadOnlySpan<byte> bytes) => new(
        bytes[0] == 1,
        new DateTimeOffset(BinaryPrimitives.ReadInt64BigEndian(bytes[1..]), TimeSpan.Zero),
        new Guid(bytes[(1 + sizeof(long))..], bigEndian: true));
}
