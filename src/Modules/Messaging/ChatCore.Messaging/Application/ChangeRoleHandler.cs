using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record ChangeRoleCommand(
    Caller Actor, Guid ConversationId, Guid UserId, string? Role, RequestOrigin Origin);

/// <summary>Promotes and demotes admins and transfers the ownership of a group (FR-025, flow F18).</summary>
internal sealed class ChangeRoleHandler(
    IFeatureFlags flags,
    IUserDirectory directory,
    IMembershipStore store,
    IRateLimiter limiter,
    SystemMessages messages,
    TimeProvider time)
{
    public const string Flag = "conversations.change_roles";

    /// <summary>The member as they are now. Repeating a request changes nothing and gives the same answer.</summary>
    public async Task<Result<MemberView>> HandleAsync(ChangeRoleCommand command, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        var (actor, conversation, person) = (command.Actor, command.ConversationId, command.UserId);
        const string Field = "/role";
        if (command.Role is not { } role)
        {
            return Failure.Required(Field);
        }

        if (role is not ("owner" or "admin" or "member"))
        {
            return Failure.Invalid(Field, "unknown", "The role is owner, admin or member.");
        }

        // The ownership can always be transferred: without that, an owner could not leave (BR-007).
        if (role != "owner" && !await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        // It posts a message, so it counts as one.
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SendPerUser, actor.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        // Without the lock, so that nobody can hold up a conversation they have no rights in. The store checks again.
        var roster = await store.ReadAsync(
            conversation, actor.WorkspaceId, [actor.UserId, person], cancellationToken);
        var plan = roster?.PlanRoleChange(actor.UserId, person, role) ?? Failure.NotFound;
        if (!plan.IsSuccess)
        {
            return plan.Failure;
        }

        // Before the transaction, which holds the lock, and so that a failure here leaves nothing half done.
        var people = await directory.FindAsync(actor.WorkspaceId, [person], cancellationToken);
        // Nobody could take the ownership back from an account that nobody can use. Like adding such a person, the
        // refusal does not say why.
        if (plan.Value is RoleChange.Transfer && people.GetValueOrDefault(person) is not { IsActive: true })
        {
            return new Failure(
                FailureKind.RuleViolation, "group.cannot_be_owner", "This person cannot become the owner.");
        }

        // Also when there seems to be nothing to do, which may be different under the lock.
        var draft = await messages.PrepareAsync(
            actor,
            conversation,
            RoleMessageHandler.TypeFor(role),
            RoleMessageHandler.CreateContent(actor.UserId, person, role),
            cancellationToken);
        if (!draft.IsSuccess)
        {
            return draft.Failure;
        }

        var stored = await store.ChangeRoleAsync(
            new MembershipChange(conversation, actor.WorkspaceId, actor.UserId, UuidV7.Create(time), draft.Value),
            person,
            role,
            MessagingAudit.RoleChanged(actor.WorkspaceId, actor.UserId, conversation, person, role, command.Origin),
            cancellationToken);
        if (!stored.IsSuccess)
        {
            return stored.Failure;
        }

        if (stored.Value.Message is { } message)
        {
            messages.Deliver(message, receivedAt);
        }

        return MemberView.From(stored.Value.Member, people);
    }
}
