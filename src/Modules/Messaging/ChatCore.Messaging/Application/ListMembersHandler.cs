using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Paging;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

internal sealed record ListMembersQuery(Caller Reader, Guid ConversationId, string? Cursor, int? Limit);

/// <summary>Member in conversation.schema.json.</summary>
/// <param name="User">The public data as it is now.</param>
/// <param name="MemberType">The kind of member.</param>
/// <param name="Role">The role in the conversation.</param>
/// <param name="JoinedAt">When the current membership began.</param>
/// <param name="LeftAt">Null for everybody who is listed: only current members are.</param>
internal sealed record MemberView(
    UserPublic User, string MemberType, string Role, DateTime JoinedAt, DateTime? LeftAt = null)
{
    /// <summary>Somebody without an account any more looks like a deleted account.</summary>
    public static MemberView From(Member member, IReadOnlyDictionary<Guid, DirectoryEntry> people) => new(
        people.GetValueOrDefault(member.UserId)?.User ?? UserPublic.DeletedUser(member.UserId),
        member.MemberType,
        member.Role,
        member.JoinedAt);
}

/// <param name="Items">The members in the order of their IDs.</param>
/// <param name="NextCursor">Null on the last page.</param>
internal sealed record MemberPage(IReadOnlyList<MemberView> Items, string? NextCursor);

/// <summary>The current members of a conversation, for its current members only (BR-008).</summary>
internal sealed class ListMembersHandler(
    IMembershipStore store, IUserDirectory directory, IRateLimiter limiter, CursorProtector cursors)
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 100;
    private const int PositionLength = 16;

    public async Task<Result<MemberPage>> HandleAsync(ListMembersQuery query, CancellationToken cancellationToken)
    {
        var (reader, conversation) = (query.Reader, query.ConversationId);
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SyncPerUser, reader.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        if (query.Limit is < 1 or > MaxLimit)
        {
            return Failure.Invalid("/limit", "out_of_range", $"The limit is between 1 and {MaxLimit}.");
        }

        var context = $"members:{reader.UserId}:{conversation}";
        Guid? after = null;
        if (query.Cursor is not null)
        {
            if (cursors.Read(context, query.Cursor) is not { Length: PositionLength } bytes)
            {
                return Failure.Invalid("/cursor", "invalid", "The cursor does not belong to this list.");
            }

            after = new Guid(bytes, bigEndian: true);
        }

        var limit = query.Limit ?? DefaultLimit;
        var members = await store.ListAsync(
            conversation, reader.WorkspaceId, reader.UserId, after, limit + 1, cancellationToken);
        if (members is null)
        {
            return Failure.NotFound;
        }

        var page = members.Take(limit).ToArray();
        // One question for the whole page (FM-08), when the query above is over.
        var people = await directory.FindAsync(
            reader.WorkspaceId, [.. page.Select(member => member.UserId)], cancellationToken);
        return new MemberPage(
            [.. page.Select(member => MemberView.From(member, people))],
            members.Count > limit ? cursors.Protect(context, page[^1].UserId.ToByteArray(bigEndian: true)) : null);
    }
}
