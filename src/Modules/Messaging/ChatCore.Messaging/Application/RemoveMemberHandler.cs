using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

internal sealed record RemoveMemberCommand(Caller Actor, Guid ConversationId, Guid UserId, RequestOrigin Origin);

/// <summary>Removes somebody from a group, or lets the caller leave it (FR-024, flow F18).</summary>
internal sealed class RemoveMemberHandler(
    IMembershipStore store, IRateLimiter limiter, SystemMessages messages, TimeProvider time)
{
    /// <summary>Null when the person is not a member any more, now or already before.</summary>
    public async Task<Failure?> HandleAsync(RemoveMemberCommand command, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        var (actor, conversation, person) = (command.Actor, command.ConversationId, command.UserId);
        // It posts a message, so it counts as one. The limit of the conversation does not apply: who floods a group must
        // not be able to prevent their own removal.
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SendPerUser, actor.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        // Without the lock, so that nobody can hold up a conversation they have no rights in. The store checks again.
        var roster = await store.ReadAsync(
            conversation, actor.WorkspaceId, [actor.UserId, person], cancellationToken);
        var plan = roster?.PlanRemoval(actor.UserId, person) ?? Failure.NotFound;
        if (!plan.IsSuccess)
        {
            return plan.Failure;
        }

        if (plan.Value is Removal.AlreadyGone)
        {
            return null;
        }

        var hasLeft = actor.UserId == person;
        var type = hasLeft ? MemberMessageHandler.Left : MemberMessageHandler.Removed;
        var draft = await messages.PrepareAsync(
            actor,
            conversation,
            type,
            MemberMessageHandler.CreateContent(type, actor.UserId, hasLeft ? null : [person]),
            cancellationToken);
        if (!draft.IsSuccess)
        {
            return draft.Failure;
        }

        var stored = await store.RemoveAsync(
            new MembershipChange(conversation, actor.WorkspaceId, actor.UserId, UuidV7.Create(time), draft.Value),
            person,
            hasLeft ? null : MessagingAudit.MemberRemoved(
                actor.WorkspaceId, actor.UserId, conversation, person, command.Origin),
            cancellationToken);
        if (stored.IsSuccess && stored.Value is { } message)
        {
            messages.Deliver(message, receivedAt);
        }

        return stored.Failure;
    }
}
