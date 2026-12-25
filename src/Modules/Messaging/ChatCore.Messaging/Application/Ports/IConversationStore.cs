using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Ports;

/// <summary>A group that does not exist yet, with its first message, which has passed the hooks.</summary>
/// <param name="WorkspaceId">The workspace of the owner.</param>
/// <param name="OwnerId">The creator (BR-007).</param>
/// <param name="OtherMemberIds">Distinct, and without the owner.</param>
/// <param name="Title">1 to 100 characters (BR-005).</param>
/// <param name="FirstMessageId">The ID of the system message.</param>
/// <param name="FirstMessage">The system message; it names the ID of the group.</param>
internal sealed record NewGroup(
    Guid WorkspaceId,
    Guid OwnerId,
    IReadOnlyList<Guid> OtherMemberIds,
    string Title,
    Guid FirstMessageId,
    MessageDraft FirstMessage)
{
    public Guid Id => FirstMessage.ConversationId;
}

/// <summary><paramref name="FirstMessage"/> is null when the group had been created by an earlier request.</summary>
internal sealed record GroupCreation(StoredResponse Response, Message? FirstMessage);

/// <summary>Stores conversations and their members. Messages in an existing conversation belong to IMessageStore.</summary>
internal interface IConversationStore
{
    /// <summary>
    /// Stores the group, its members, the system message with seq 1 and the events in one transaction (INV-22). With
    /// <paramref name="request"/>, a repeated request gets the first response and creates nothing.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <param name="request">Null when the client sent no Idempotency-Key.</param>
    /// <param name="respond">Makes the response from the group as its owner sees it.</param>
    /// <param name="cancellationToken">Used until the commit.</param>
    Task<Result<GroupCreation>> CreateGroupAsync(
        NewGroup group,
        IdempotentRequest? request,
        Func<InboxEntry, StoredResponse> respond,
        CancellationToken cancellationToken);
}
