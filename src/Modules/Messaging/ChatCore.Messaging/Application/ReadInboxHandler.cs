using System.Buffers.Binary;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Data;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;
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
    string RequestState);

/// <summary>ConversationSummary in conversation.schema.json.</summary>
internal sealed record ConversationSummaryView(
    Guid Id,
    string Kind,
    string? Title,
    Guid? AvatarAttachmentId,
    object? Peer,
    string Status,
    HeadView Head,
    DateTime LastActivityAt,
    int MemberCount,
    MessageView? LastMessage,
    MyMembershipView Me);

/// <param name="Items">The conversations.</param>
/// <param name="NextCursor">Null on the last page.</param>
/// <param name="ServerTime">When the page was read, which is up to two seconds ago for a cached one.</param>
/// <param name="DataEpoch">For clients without a WebSocket.</param>
internal sealed record InboxPage(
    IReadOnlyList<ConversationSummaryView> Items, string? NextCursor, DateTime ServerTime, int DataEpoch);

/// <summary>The conversation list, and step 1 of a sync: which conversations have changed (FR-027, ADR-0009 §1).</summary>
internal sealed class ReadInboxHandler(
    IInboxStore store,
    IInboxCache cache,
    IRateLimiter limiter,
    CursorProtector cursors,
    DataEpochSource epochs,
    TimeProvider time)
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 100;
    private const int PositionLength = 1 + sizeof(long) + 16;

    public async Task<Result<JsonElement>> HandleAsync(ReadInboxQuery query, CancellationToken cancellationToken)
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

        // Only values that were checked, so a client cannot fill the cache with keys of its own.
        var limit = query.Limit ?? DefaultLimit;
        var name = $"{query.Reader.WorkspaceId}:{filter}:{limit}:{query.Cursor}";
        if (await cache.FindAsync(user, name, cancellationToken) is { } cached)
        {
            return cached;
        }

        // Before the query: the page contains everything that was committed until then.
        var now = time.GetUtcNow();
        var entries = await store.ReadAsync(
            query.Reader.WorkspaceId, user, filter, after, limit + 1, cancellationToken);
        var items = entries.Take(limit).ToArray();
        var page = JsonSerializer.SerializeToElement(
            new InboxPage(
                [.. items.Select(entry => ToView(user, entry))],
                entries.Count > limit ? cursors.Protect(context, WritePosition(items[^1].Position)) : null,
                now.UtcDateTime,
                await epochs.GetAsync(cancellationToken)),
            WireJson.Options);
        cache.Store(user, name, page);
        return page;
    }

    private static InboxFilter? ParseFilter(string? filter) => filter switch
    {
        null or "main" => InboxFilter.Main,
        "archived" => InboxFilter.Archived,
        "requests" => InboxFilter.Requests,
        _ => null,
    };

    internal static ConversationSummaryView ToView(Guid reader, InboxEntry entry)
    {
        var window = new Domain.ReadWindow(entry.JoinedAtSeq, Math.Min(entry.LeftAtSeq ?? long.MaxValue, entry.LastSeq));
        var isMember = entry.LeftAtSeq is null;
        return new ConversationSummaryView(
            entry.Id,
            entry.Kind,
            entry.Title,
            entry.AvatarAttachmentId,
            Peer: null, // Names and pictures come with the accounts (STORY-0101).
            entry.Status,
            // A former member does not learn how the conversation goes on (BR-008). Zero means "not told" (OQ-029).
            new HeadView(window.LastSeq, isMember ? entry.LastModSeq : 0, isMember ? entry.MembershipVersion : 0),
            entry.Position.Activity.UtcDateTime,
            entry.MemberCount,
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
                entry.RequestState));
    }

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
