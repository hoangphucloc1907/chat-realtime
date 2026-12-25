using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Ports;

/// <param name="ConversationId">The group.</param>
/// <param name="WorkspaceId">The workspace of the actor.</param>
/// <param name="ActorId">Who changes the members.</param>
/// <param name="MessageId">The ID of the system message.</param>
/// <param name="Message">It has passed the hooks and names the people. Null when nobody is left to add.</param>
internal sealed record MembershipChange(
    Guid ConversationId, Guid WorkspaceId, Guid ActorId, Guid MessageId, MessageDraft? Message);

/// <param name="IsOutdated">Somebody changed the members since the plan was made. Nothing was stored; plan again.</param>
/// <param name="Response">The answer to the client, or null when outdated.</param>
/// <param name="Message">The stored system message, or null when nothing was changed.</param>
internal sealed record AdditionOutcome(bool IsOutdated, StoredResponse? Response, Message? Message);

/// <summary>
/// Changes the members of existing groups. Every change locks the row of the conversation, like a message that is sent:
/// so all of them happen one after the other, and the read windows fit the seqs exactly (INV-12, INV-13, INV-17).
/// </summary>
internal interface IMembershipStore
{
    /// <summary>
    /// The state at this moment, without a lock. Null when there is no such conversation in the workspace, or it is
    /// archived.
    /// </summary>
    Task<Roster?> ReadAsync(
        Guid conversationId, Guid workspaceId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>
    /// Stores members, system message, events and the answer in one transaction, if <paramref name="plan"/> is still what
    /// the rules say. With <paramref name="request"/>, a repeated request gets the first answer and changes nothing.
    /// </summary>
    /// <param name="change">The change.</param>
    /// <param name="plan">Made from <see cref="ReadAsync"/>.</param>
    /// <param name="request">Null when the client sent no Idempotency-Key.</param>
    /// <param name="response">The answer if the plan is carried out.</param>
    /// <param name="cancellationToken">Used until the commit.</param>
    Task<Result<AdditionOutcome>> AddAsync(
        MembershipChange change,
        Addition plan,
        IdempotentRequest? request,
        StoredResponse response,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ends the membership with the system message as the last one the person can read. The value is null when the person
    /// was not a member any more; then <paramref name="auditEntry"/> is not written either.
    /// </summary>
    Task<Result<Message?>> RemoveAsync(
        MembershipChange change, Guid personId, AuditEntry? auditEntry, CancellationToken cancellationToken);
}
