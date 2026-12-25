namespace ChatCore.Identity.Contracts;

/// <summary>
/// The sessions that ended a short time ago (ADR-0013 §5), for the roles that hold or close connections. Unlike the api
/// they have no other source, so both methods throw when Valkey does not answer.
/// </summary>
public interface IEndedSessions
{
    /// <summary>Remembers the session for as long as an access token of it can be valid. May be repeated.</summary>
    Task AddAsync(Guid sessionId, CancellationToken cancellationToken);

    Task<bool> ContainsAsync(Guid sessionId, CancellationToken cancellationToken);
}
