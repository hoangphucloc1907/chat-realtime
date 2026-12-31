namespace ChatCore.Messaging.Contracts;

/// <summary>Who is in a conversation with whom, for other modules (ADR-0002). For the worker role.</summary>
public interface IMembershipQuery
{
    /// <summary>
    /// Everybody who shares a conversation with the user now (BR-016). Without former members, and without conversations
    /// that one of the two has not accepted (BR-019), as for receipts.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> FindPeopleSharingAsync(Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<Guid>> FindMembersAsync(Guid conversationId, CancellationToken cancellationToken);
}
