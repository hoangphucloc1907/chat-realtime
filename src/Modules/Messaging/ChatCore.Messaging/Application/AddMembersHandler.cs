using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record AddMembersCommand(
    Caller Actor, Guid ConversationId, IReadOnlyList<Guid>? UserIds, string? IdempotencyKey);

internal sealed record RejectedPerson(Guid UserId, string Reason);

internal sealed record AddMembersResult(IReadOnlyList<Guid> Added, IReadOnlyList<RejectedPerson> Rejected);

/// <summary>
/// Adds people to a group (FR-023, flow F18). The system message names exactly those who are added and has to pass the
/// hooks before the transaction. So a plan is made first; if the members have changed by the time the group is locked,
/// nothing is stored and a new plan is made.
/// </summary>
internal sealed class AddMembersHandler(
    IFeatureFlags flags,
    IUserDirectory directory,
    IMembershipStore store,
    IIdempotencyKeys idempotency,
    IRateLimiter limiter,
    SystemMessages messages,
    TimeProvider time)
{
    public const string Flag = "conversations.add_members";
    private const int Ok = 200;
    private const int MaxPeople = 100;

    // Each one fails only because somebody else has changed the membership of one of these very people.
    private const int MaxAttempts = 10;

    public async Task<Result<StoredResponse>> HandleAsync(
        AddMembersCommand command, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        if (Validate(command.UserIds) is { } invalid)
        {
            return invalid;
        }

        IdempotentRequest? request = null;
        if (command.IdempotencyKey is not null)
        {
            var identified = IdempotentRequest.Create(
                command.Actor.UserId,
                command.IdempotencyKey,
                $"POST /v1/conversations/{command.ConversationId}/members",
                new { UserIds = command.UserIds!.Order() });
            if (!identified.IsSuccess)
            {
                return identified.Failure;
            }

            request = identified.Value;
            // Before everything that may refuse now what it allowed then.
            var earlier = await idempotency.FindAsync(request, cancellationToken);
            if (!earlier.IsSuccess)
            {
                return earlier.Failure;
            }

            if (earlier.Value is { } response)
            {
                return response;
            }
        }

        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        // It posts a message, so it counts as one.
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SendPerUser, command.Actor.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var outcome = await TryAddAsync(command, request, cancellationToken);
            if (!outcome.IsSuccess)
            {
                return await FindAnswerOfTwinAsync(request, cancellationToken) is { } answer
                    ? answer
                    : outcome.Failure;
            }

            if (outcome.Value.IsOutdated)
            {
                continue;
            }

            if (outcome.Value.Message is { } message)
            {
                messages.Deliver(message, receivedAt);
            }

            return outcome.Value.Response!;
        }

        return new Failure(FailureKind.Unavailable, "members_changing", "The members keep changing. Try again.");
    }

    private async Task<Result<AdditionOutcome>> TryAddAsync(
        AddMembersCommand command, IdempotentRequest? request, CancellationToken cancellationToken)
    {
        var (actor, conversation, people) = (command.Actor, command.ConversationId, command.UserIds!);
        var roster = await store.ReadAsync(
            conversation, actor.WorkspaceId, [actor.UserId, .. people], cancellationToken);
        if (roster is null)
        {
            return Failure.NotFound;
        }

        // Before the transaction, which holds the lock of the conversation. An account that is suspended after this moment
        // is added, as if the request had come a little earlier.
        // STORY-0901: people with a block between them and the actor belong to those who cannot be added.
        var accounts = await directory.FindAsync(actor.WorkspaceId, people, cancellationToken);
        var candidates = people
            .Where(person => roster.IsCurrent(person) || accounts.GetValueOrDefault(person) is { IsActive: true })
            .ToArray();
        var plan = roster.PlanAddition(actor.UserId, candidates);
        if (!plan.IsSuccess)
        {
            return plan.Failure;
        }

        MessageDraft? draft = null;
        if (plan.Value.Added.Count > 0)
        {
            var prepared = await messages.PrepareAsync(
                actor,
                conversation,
                MemberMessageHandler.Added,
                MemberMessageHandler.CreateContent(MemberMessageHandler.Added, actor.UserId, plan.Value.Added),
                cancellationToken);
            if (!prepared.IsSuccess)
            {
                return prepared.Failure;
            }

            draft = prepared.Value;
        }

        return await store.AddAsync(
            new MembershipChange(conversation, actor.WorkspaceId, actor.UserId, UuidV7.Create(time), draft),
            plan.Value,
            request,
            ToResponse(people, plan.Value),
            cancellationToken);
    }

    /// <summary>
    /// The same request may have been carried out since the first look, and may be the very reason for the refusal: it
    /// has taken the last free place.
    /// </summary>
    private async Task<StoredResponse?> FindAnswerOfTwinAsync(
        IdempotentRequest? request, CancellationToken cancellationToken) =>
        request is null ? null : (await idempotency.FindAsync(request, cancellationToken)).Value;

    private static StoredResponse ToResponse(IReadOnlyList<Guid> people, Addition plan) => new(
        Ok,
        JsonSerializer.SerializeToElement(
            new AddMembersResult(
                plan.Added,
                [.. people.Except(plan.Added).Select(person => new RejectedPerson(
                    person, plan.AlreadyMembers.Contains(person) ? "already_member" : "cannot_add"))]),
            WireJson.Options));

    private static Failure? Validate(IReadOnlyList<Guid>? userIds)
    {
        const string Field = "/user_ids";
        return userIds switch
        {
            null or { Count: 0 } => Failure.Required(Field),
            { Count: > MaxPeople } => Failure.Invalid(
                Field, "too_many", $"At most {MaxPeople} people can be added at once."),
            _ when userIds.Distinct().Count() < userIds.Count => Failure.Invalid(
                Field, "duplicate", "A person is in the list more than once."),
            _ => null,
        };
    }
}
