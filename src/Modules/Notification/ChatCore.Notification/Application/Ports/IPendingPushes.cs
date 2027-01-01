namespace ChatCore.Notification.Application.Ports;

/// <summary>Somebody who may have to be told about a conversation, claimed by this worker until <paramref name="Lease"/>.</summary>
/// <param name="UserId">Whom to tell.</param>
/// <param name="ConversationId">About what.</param>
/// <param name="DueAt">Since when somebody should have looked.</param>
/// <param name="Lease">Afterwards another worker may look.</param>
/// <param name="DoneSeq">Up to here everything was pushed or seen.</param>
/// <param name="LastPushAt">When something was pushed last.</param>
/// <param name="SentSeq">The newest message that was sent.</param>
/// <param name="MissingOn">The subscriptions that have not got that one yet.</param>
/// <param name="Failures">How often nobody could be reached, one after the other.</param>
internal sealed record PendingPush(
    Guid UserId,
    Guid ConversationId,
    DateTimeOffset DueAt,
    DateTimeOffset Lease,
    long DoneSeq,
    DateTimeOffset? LastPushAt,
    long SentSeq,
    IReadOnlyList<Guid> MissingOn,
    int Failures);

/// <summary>
/// Who has to be looked at, and when. Durable, so that waiting survives the end of a worker, and shared, so that two workers
/// do not look at the same person at once.
/// </summary>
internal interface IPendingPushes
{
    /// <summary>
    /// Something new is in the conversation: those of these people who have a browser with notifications are looked at now,
    /// or when their pause after the last push is over. Whoever waits already stays as they are, because every look reads
    /// everything anew. Only who waits for a push service that failed is looked at earlier: their other browsers may work.
    /// </summary>
    Task NoteAsync(
        Guid conversationId, IReadOnlyCollection<Guid> people, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Those who are due, for this worker alone. What arrives for them from now on makes them due again after
    /// <see cref="FinishAsync"/>. A worker that dies gives them back when the lease is over.
    /// </summary>
    Task<IReadOnlyList<PendingPush>> ClaimAsync(
        int limit, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Stores what came of the look; nothing when somebody else has the lease by now.</summary>
    /// <param name="push">As it is from now on.</param>
    /// <param name="lookAgainAt">Null when nothing is left.</param>
    /// <param name="now">The time of the worker.</param>
    /// <param name="cancellationToken">Ends the waiting.</param>
    Task FinishAsync(
        PendingPush push, DateTimeOffset? lookAgainAt, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Deletes those that nobody has looked at since then and that wait for nothing.</summary>
    Task ClearAsync(DateTimeOffset before, CancellationToken cancellationToken);
}
