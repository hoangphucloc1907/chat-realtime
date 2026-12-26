using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

internal sealed record ListChangesQuery(Caller Reader, Guid ConversationId, long? AfterModSeq, int? Limit);

/// <summary>The messages in their current state, in ascending order of mod_seq.</summary>
internal sealed record ChangesPage(IReadOnlyList<MessageView> Items, bool HasMore);

/// <summary>
/// What has changed in messages that a client has already: edits, recalls, reactions (ADR-0009 §3). A message that changes
/// again moves to the end, so reading on after the last mod_seq never misses the newest state.
/// </summary>
internal sealed class ListChangesHandler(IMessageStore store, IRateLimiter limiter)
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 100;
    private const long MaxSeq = 9_007_199_254_740_991; // The largest integer of JavaScript.

    public async Task<Result<ChangesPage>> HandleAsync(ListChangesQuery query, CancellationToken cancellationToken)
    {
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SyncPerUser, query.Reader.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        if (Validate(query) is { } invalid)
        {
            return invalid;
        }

        if (await store.FindMembershipAsync(
            query.ConversationId, query.Reader.WorkspaceId, query.Reader.UserId, cancellationToken) is null)
        {
            return Failure.NotFound;
        }

        var limit = query.Limit ?? DefaultLimit;
        var messages = await store.ReadChangesAsync(
            query.ConversationId, query.Reader.UserId, query.AfterModSeq!.Value, limit + 1, cancellationToken);
        return new ChangesPage(
            [.. messages.Take(limit).Select(message => MessageView.For(query.Reader.UserId, message))],
            HasMore: messages.Count > limit);
    }

    private static Failure? Validate(ListChangesQuery query) => query switch
    {
        { AfterModSeq: null } => Failure.Required("/after_mod_seq"),
        { AfterModSeq: < 0 or > MaxSeq } =>
            Failure.Invalid("/after_mod_seq", "out_of_range", "The mod_seq is out of range."),
        { Limit: < 1 or > MaxLimit } =>
            Failure.Invalid("/limit", "out_of_range", $"The limit is between 1 and {MaxLimit}."),
        _ => null,
    };
}
