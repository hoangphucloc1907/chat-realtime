namespace ChatCore.Presence.Contracts;

/// <summary>What other modules may ask about people, only in the worker.</summary>
public interface IPresenceQuery
{
    /// <summary>
    /// Those of these people who are active now: the page was visible on one of their devices within the last 30 seconds
    /// (BR-020). Whoever nothing is known about is not. Throws while Valkey is away, because then nobody knows.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindActiveAsync(IReadOnlyCollection<Guid> userIds);
}
