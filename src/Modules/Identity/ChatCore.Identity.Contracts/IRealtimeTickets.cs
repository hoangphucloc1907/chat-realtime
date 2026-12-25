namespace ChatCore.Identity.Contracts;

/// <summary>Who opens a realtime connection, and until when the session lasts if nobody refreshes it.</summary>
public sealed record ConnectionIdentity(
    Guid UserId, Guid SessionId, Guid DeviceId, Guid WorkspaceId, DateTimeOffset SessionExpiresAt);

/// <summary>Checks the ticket with which a client opens the WebSocket (ADR-0013 §6).</summary>
public interface IRealtimeTickets
{
    /// <summary>Uses the ticket up; null when it is unknown, expired or already used.</summary>
    ValueTask<ConnectionIdentity?> ConsumeAsync(string ticket, CancellationToken cancellationToken);
}
