using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record CreateGroupCommand(
    Caller Creator, string? Title, IReadOnlyList<Guid>? MemberIds, string? IdempotencyKey);

/// <summary>
/// Creates a group (FR-022, flow F18). The first message goes through the extension points of the send pipeline: its
/// type is registered, the before_persist hooks check it, and the after_persist hooks deliver it. Only the transaction
/// differs, because group, members and message are stored together (INV-22).
/// </summary>
internal sealed class CreateGroupHandler(
    IUserDirectory directory,
    BeforePersistPipeline beforePersist,
    IConversationStore store,
    IIdempotencyKeys idempotency,
    IRateLimiter limiter,
    AfterPersistDispatcher afterPersist,
    TimeProvider time)
{
    public const string Route = "/v1/conversations/groups";
    private const int Created = 201;
    private const int MaxTitleLength = 100;
    private const int MaxOtherMembers = 499; // BR-005: 500 with the owner.
    private static readonly JsonElement _noMetadata = JsonDocument.Parse("{}").RootElement;

    public async Task<Result<StoredResponse>> HandleAsync(
        CreateGroupCommand command, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        var owner = command.Creator.UserId;
        var title = CheckTitle(command.Title);
        if (!title.IsSuccess)
        {
            return title.Failure;
        }

        if (CheckMembers(command.MemberIds) is { } invalid)
        {
            return invalid;
        }

        Guid[] others = [.. command.MemberIds!.Where(member => member != owner)];
        IdempotentRequest? request = null;
        if (command.IdempotencyKey is not null)
        {
            var identified = IdempotentRequest.Create(
                owner, command.IdempotencyKey, $"POST {Route}", new { Title = title.Value, MemberIds = others.Order() });
            if (!identified.IsSuccess)
            {
                return identified.Failure;
            }

            request = identified.Value;
            // Before the limit and the hooks. They may refuse now what they allowed then, and the client would show a
            // group as failed that everyone else sees.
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

        if (await CheckPeopleAsync(command, cancellationToken) is { } refused)
        {
            // The same request may have been carried out since the first look, and the account suspended after that.
            return request is not null
                && (await idempotency.FindAsync(request, cancellationToken)).Value is { } answer ? answer : refused;
        }

        var limit = RateLimitKey.For(RateLimitScope.CreateGroupPerUser, owner);
        var decision = await limiter.AcquireAsync([limit], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        Result<GroupCreation>? creation = null;
        try
        {
            creation = await CreateAsync(command.Creator, title.Value, others, request, cancellationToken);
        }
        finally
        {
            if (creation?.Value?.FirstMessage is null)
            {
                // Nothing was created, also when an exception says so, and then it does not count (BR-025).
                await limiter.ReturnAsync(limit, CancellationToken.None);
            }
        }

        if (creation.Value?.FirstMessage is not { } message)
        {
            return creation.IsSuccess ? creation.Value.Response : creation.Failure;
        }

        afterPersist.Enqueue(new PersistedMessage(
            message.Id,
            message.ConversationId,
            message.Seq,
            message.SenderId,
            command.Creator.DeviceId,
            ClientMsgId: null,
            message.Type,
            message.Content!.Value,
            message.Metadata,
            message.Fallback!,
            message.CreatedAt,
            receivedAt));
        return creation.Value.Response;
    }

    /// <summary>
    /// Names the first person who cannot be in a group, but not why. The answer to a repeated request is given before, so
    /// an account that was suspended meanwhile does not change it.
    /// </summary>
    private async Task<Failure?> CheckPeopleAsync(CreateGroupCommand command, CancellationToken cancellationToken)
    {
        var owner = command.Creator.UserId;
        var members = command.MemberIds!;
        // A refusal does not count towards the limit of BR-025, so this one stops people from testing accounts (SEC-003).
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.CheckPeoplePerUser, owner)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        var people = await directory.FindAsync(command.Creator.WorkspaceId, members, cancellationToken);
        for (var index = 0; index < members.Count; index++)
        {
            // STORY-0901: a block between this person and the owner belongs here as well, with the same answer.
            if (members[index] != owner && people.GetValueOrDefault(members[index]) is not { IsActive: true })
            {
                return new Failure(
                    FailureKind.RuleViolation, "cannot_add", "This person cannot be added.", $"/member_ids/{index}");
            }
        }

        return null;
    }

    private async Task<Result<GroupCreation>> CreateAsync(
        Caller creator, string title, Guid[] others, IdempotentRequest? request, CancellationToken cancellationToken)
    {
        var messageId = UuidV7.Create(time);
        // Before the transaction, like every message (ADR-0007).
        var draft = await beforePersist.RunAsync(
            new MessageDraft(
                UuidV7.Create(time),
                messageId,
                GroupCreatedMessageHandler.TypeName,
                GroupCreatedMessageHandler.CreateContent(creator.UserId, title),
                _noMetadata,
                Fallback: ""),
            new SendContext(creator, PrincipalKinds.System),
            cancellationToken);
        return draft.IsSuccess
            ? await store.CreateGroupAsync(
                new NewGroup(creator.WorkspaceId, creator.UserId, others, title, messageId, draft.Value),
                request,
                entry => new StoredResponse(
                    Created,
                    JsonSerializer.SerializeToElement(ReadInboxHandler.ToView(creator.UserId, entry), WireJson.Options)),
                cancellationToken)
            : draft.Failure;
    }

    private static Result<string> CheckTitle(string? title)
    {
        const string Field = "/title";
        title = title?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            return Failure.Invalid(Field, "required", "The group needs a name.");
        }

        // Code points, as PostgreSQL counts them.
        if (title.EnumerateRunes().Count() > MaxTitleLength)
        {
            return Failure.Invalid(Field, "too_long", $"The name is longer than {MaxTitleLength} characters.");
        }

        // Line breaks would break every list that shows the name, and PostgreSQL cannot store U+0000.
        return title.Any(char.IsControl)
            ? Failure.Invalid(Field, "invalid_value", "The name contains a control character.")
            : title;
    }

    private static Failure? CheckMembers(IReadOnlyList<Guid>? members)
    {
        const string Field = "/member_ids";
        return members switch
        {
            null => Failure.Invalid(Field, "required", "The field is required."),
            { Count: > MaxOtherMembers } => Failure.Invalid(
                Field, "too_many", $"A group has at most {MaxOtherMembers + 1} members, including the owner."),
            _ when members.Distinct().Count() < members.Count => Failure.Invalid(
                Field, "duplicate", "A person is in the list more than once."),
            _ => null,
        };
    }
}
