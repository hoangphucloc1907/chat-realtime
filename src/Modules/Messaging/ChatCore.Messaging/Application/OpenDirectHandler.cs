using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record OpenDirectCommand(Caller Caller, Guid? UserId);

internal sealed record OpenedDirect(ConversationSummaryView Conversation, bool Created);

/// <summary>
/// Opens the 1-1 conversation with a person, or creates it (FR-021, BR-004, flow F18). The pair is the key of the
/// conversation, so a repeated request finds it and needs no Idempotency-Key.
/// </summary>
internal sealed class OpenDirectHandler(
    IFeatureFlags flags,
    IUserDirectory directory,
    IConversationStore conversations,
    IInboxStore inbox,
    IRateLimiter limiter,
    TimeProvider time)
{
    /// <summary>Only for new conversations; those that exist can always be opened.</summary>
    public const string Flag = "conversations.create_direct";
    public const string Route = "/v1/conversations/direct";

    public async Task<Result<OpenedDirect>> HandleAsync(OpenDirectCommand command, CancellationToken cancellationToken)
    {
        var me = command.Caller;
        if (command.UserId is not { } peer)
        {
            return Failure.Required("/user_id");
        }

        if (peer == me.UserId)
        {
            return new Failure(
                FailureKind.RuleViolation,
                "conversation.with_yourself",
                "A conversation needs another person.");
        }

        var existing = await conversations.FindDirectAsync(me.WorkspaceId, me.UserId, peer, cancellationToken);
        if (existing is null)
        {
            // A refusal does not count towards the limit of BR-025, so this one stops people from testing accounts (SEC-003).
            var decision = await limiter.AcquireAsync(
                [RateLimitKey.For(RateLimitScope.CheckPeoplePerUser, me.UserId)], cancellationToken);
            if (!decision.IsAllowed)
            {
                return Failure.RateLimited(decision.RetryAfter);
            }
        }

        var people = await directory.FindAsync(me.WorkspaceId, [peer], cancellationToken);
        var isCreated = false;
        if (existing is not { } id)
        {
            // The account may be suspended between this check and the commit. The conversation is then the same as one that
            // was opened a moment earlier: it stays, and nobody can sign in to the account.
            // STORY-0901: a block between the two belongs here as well, with the same answer.
            if (people.GetValueOrDefault(peer) is not { IsActive: true }
                || !await flags.IsEnabledAsync(Flag, cancellationToken))
            {
                return Failure.NotFound;
            }

            var creation = await CreateAsync(me, peer, cancellationToken);
            if (!creation.IsSuccess)
            {
                return creation.Failure;
            }

            (id, isCreated) = (creation.Value.Id, creation.Value.IsCreated);
        }

        // The same as a sync returns, so a client may store it as it is.
        var entries = await inbox.FindAsync(id, [me.UserId], cancellationToken);
        return entries.TryGetValue(me.UserId, out var entry)
            ? new OpenedDirect(ReadInboxHandler.ToView(me.UserId, entry, people), isCreated)
            : Failure.NotFound;
    }

    private async Task<Result<DirectCreation>> CreateAsync(Caller me, Guid peer, CancellationToken cancellationToken)
    {
        var limit = RateLimitKey.For(RateLimitScope.CreateDirectPerUser, me.UserId);
        var decision = await limiter.AcquireAsync([limit], cancellationToken);
        if (!decision.IsAllowed)
        {
            // Another request for the same pair may have used the last permit, and then this one creates nothing new.
            return await conversations.FindDirectAsync(me.WorkspaceId, me.UserId, peer, cancellationToken) is { } id
                ? new DirectCreation(id, IsCreated: false)
                : Failure.RateLimited(decision.RetryAfter);
        }

        DirectCreation? creation = null;
        try
        {
            creation = await conversations.CreateDirectAsync(
                new NewDirect(UuidV7.Create(time), me.WorkspaceId, me.UserId, peer), cancellationToken);
            return creation;
        }
        finally
        {
            if (creation is not { IsCreated: true })
            {
                // Somebody else was faster, or an exception says that nothing was created (BR-025).
                await limiter.ReturnAsync(limit, CancellationToken.None);
            }
        }
    }
}
