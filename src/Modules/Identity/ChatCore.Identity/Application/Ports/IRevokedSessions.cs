namespace ChatCore.Identity.Application.Ports;

/// <summary>
/// The sessions that ended while their last access token may still be valid (ADR-0013 §5). The list only has to be kept for
/// the lifetime of an access token.
/// </summary>
internal interface IRevokedSessions
{
    /// <summary>Called after the commit. Does not throw when the list cannot be reached: the session has ended anyway.</summary>
    Task AddAsync(IReadOnlyCollection<Guid> sessions, CancellationToken cancellationToken);

    Task<bool> ContainsAsync(Guid session, CancellationToken cancellationToken);
}
