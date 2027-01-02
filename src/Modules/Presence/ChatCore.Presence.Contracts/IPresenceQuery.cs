namespace ChatCore.Presence.Contracts;

/// <param name="At">When the page was visible last, on any device, by the clock of the gateway.</param>
/// <param name="IsActive">That was within the last 30 seconds (BR-020).</param>
public readonly record struct LastVisible(DateTimeOffset At, bool IsActive);

/// <summary>What other modules may ask about people, only in the worker.</summary>
public interface IPresenceQuery
{
    /// <summary>
    /// When these people had the page in front of them last. Missing: whoever had not for some minutes, longer than a message
    /// gives a push. Throws while Valkey is away, because then nobody knows.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, LastVisible>> FindLastVisibleAsync(IReadOnlyCollection<Guid> userIds);
}
