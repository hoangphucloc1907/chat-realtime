namespace ChatCore.Presence.Application.Ports;

/// <summary>When people were last seen, durably (ADR-0011 §2). Only for the worker role.</summary>
internal interface ILastSeenStore
{
    /// <summary>An earlier time than the stored one changes nothing.</summary>
    Task SaveAsync(IReadOnlyDictionary<Guid, DateTimeOffset> seen, CancellationToken cancellationToken);

    Task<DateTimeOffset?> FindAsync(Guid userId, CancellationToken cancellationToken);
}
