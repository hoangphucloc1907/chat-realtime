using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application.Ports;

/// <param name="Stored">The pointers.</param>
/// <param name="Others">
/// Who gets a <c>receipt</c>: the other current members. Empty when nobody may be told: the person has left (BR-008), has
/// not accepted the conversation (BR-019), or the group is large.
/// </param>
/// <param name="IsCounted">A large group: only numbers are told (BR-015).</param>
internal sealed record AdvancedReceipt(StoredReceipt Stored, IReadOnlyList<Guid> Others, bool IsCounted);

/// <summary>How many of the other current members have received and read a message.</summary>
internal sealed record ReceiptCount(Guid SenderId, long Seq, int DeliveredCount, int ReadCount);

/// <summary>How far a member has received and read the messages.</summary>
internal sealed record MemberPointers(Guid UserId, long DeliveredSeq, long ReadSeq);

/// <param name="Others">The other current members who may be told about. Empty for a large group.</param>
/// <param name="IsCounted">A large group: only numbers are told (BR-015).</param>
internal sealed record KnownReceipts(IReadOnlyList<MemberPointers> Others, bool IsCounted);

/// <summary>Who of the others has received a message, and who of them has read it. Everybody except its author.</summary>
/// <param name="Delivered">By user ID, with those who have read it (BR-014).</param>
/// <param name="Read">By user ID.</param>
/// <param name="IsCounted">A large group: only numbers are told (BR-015).</param>
internal sealed record MessageRecipients(IReadOnlyList<Guid> Delivered, IReadOnlyList<Guid> Read, bool IsCounted);

/// <summary>Port: the read pointers of the members (ADR-0010).</summary>
internal interface IReceiptStore
{
    /// <summary>
    /// Moves the pointers forward, never back and never beyond the last message the person can read (INV-18). People without
    /// access are left out: this is the check of the rights that the gateway does not make (TH-01).
    /// </summary>
    /// <param name="receipts">One per person and conversation.</param>
    /// <param name="includeUnchanged">
    /// Returns also those that had nothing to move, because an earlier attempt may have stored them without telling anybody.
    /// Without it that happens only in large groups, for somebody who is exactly where they were reported: they have written a
    /// message, and nobody has counted them yet.
    /// </param>
    /// <param name="cancellationToken">Ends the write.</param>
    Task<IReadOnlyList<AdvancedReceipt>> AdvanceAsync(
        IReadOnlyCollection<MergedReceipt> receipts, bool includeUnchanged, CancellationToken cancellationToken);

    /// <summary>What a member may know about the others. Null for everybody who is not a current member.</summary>
    Task<KnownReceipts?> ReadAsync(
        Guid conversationId, Guid workspaceId, Guid readerId, CancellationToken cancellationToken);

    /// <summary>
    /// Null when the reader is not a current member or cannot read the message, and for a system message, which nobody waits
    /// for to be read.
    /// </summary>
    Task<MessageRecipients?> ReadMessageAsync(
        Guid conversationId, Guid workspaceId, Guid readerId, Guid messageId, CancellationToken cancellationToken);

    /// <summary>
    /// For the newest <paramref name="limit"/> messages after <paramref name="afterSeq"/> that were written by people who
    /// are still members; of these only the ones of <paramref name="authorId"/>, unless it is null.
    /// </summary>
    Task<IReadOnlyList<ReceiptCount>> CountAsync(
        Guid conversationId, long afterSeq, int limit, Guid? authorId, CancellationToken cancellationToken);
}
