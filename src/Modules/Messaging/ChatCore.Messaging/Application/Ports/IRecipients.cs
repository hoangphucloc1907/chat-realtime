namespace ChatCore.Messaging.Application.Ports;

/// <summary>Port: who gets something about a message in realtime (ADR-0005 §2).</summary>
internal interface IRecipients
{
    /// <summary>
    /// The people whose read window contains the message (BR-008), also those who have left since.
    /// </summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="seq">The message.</param>
    /// <param name="membershipVersion">
    /// The version of the member list in the transaction that stored the message; null when it is not known. Only with it a
    /// cached list may be used (RV-006).
    /// </param>
    /// <param name="cancellationToken">Ends the search.</param>
    Task<IReadOnlyList<Guid>> FindAsync(
        Guid conversationId, long seq, long? membershipVersion, CancellationToken cancellationToken);
}
