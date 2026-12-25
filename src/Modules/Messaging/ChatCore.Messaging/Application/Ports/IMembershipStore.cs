using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Ports;

/// <summary>A current member. The name belongs to Identity.</summary>
internal sealed record Member(Guid UserId, string MemberType, string Role, DateTime JoinedAt);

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

/// <param name="Member">The person after the change.</param>
/// <param name="Message">The stored system message, or null when the person had the role already.</param>
internal sealed record RoleOutcome(Member Member, Message? Message);

/// <summary>
/// Changes the members of existing groups. Every change locks the row of the conversation, like a message that is sent:
/// so all of them happen one after the other, and the read windows fit the seqs exactly (INV-12, INV-13, INV-17).
/// </summary>
internal interface IMembershipStore
{
    /// <summary>
    /// Up to <paramref name="limit"/> current members with an ID after <paramref name="after"/>, in the order of the IDs.
    /// The ID never changes, unlike role and time of joining, so nobody who stays is skipped or repeated between two pages.
    /// Null when the reader is not a current member of such a conversation in the workspace.
    /// </summary>
    Task<IReadOnlyList<Member>?> ListAsync(
        Guid conversationId,
        Guid workspaceId,
        Guid readerId,
        Guid? after,
        int limit,
        CancellationToken cancellationToken);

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
    /// was not a member any more; then <paramref name="auditEntry"/> is not written either. When the last member leaves,
    /// the group is archived in the same transaction (BR-007).
    /// </summary>
    Task<Result<Message?>> RemoveAsync(
        MembershipChange change, Guid personId, AuditEntry? auditEntry, CancellationToken cancellationToken);

    /// <summary>
    /// Gives the person the role. With <c>owner</c>, the actor stops being the owner in the same statement, so there is
    /// exactly one at every moment (INV-16).
    /// </summary>
    Task<Result<RoleOutcome>> ChangeRoleAsync(
        MembershipChange change, Guid personId, string role, AuditEntry auditEntry, CancellationToken cancellationToken);
}
