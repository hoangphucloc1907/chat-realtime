using ChatCore.Identity.Domain;
using ChatCore.Platform.Identity;

namespace ChatCore.Identity.Application.Ports;

/// <summary>Where a ticket waits until the gateway uses it up.</summary>
internal interface IRealtimeTicketStore
{
    /// <summary>False when it could not be stored; the ticket is worth nothing then.</summary>
    Task<bool> TryAddAsync(
        RealtimeTicket ticket, Caller owner, DateTimeOffset sessionExpiresAt, CancellationToken cancellationToken);
}
