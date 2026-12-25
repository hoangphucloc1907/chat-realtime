using ChatCore.Platform.Identity;

namespace ChatCore.Identity.Application.Ports;

/// <summary>Whether a session is still active according to the source of truth, not to the list in Valkey.</summary>
internal interface ISessionExpiry
{
    /// <summary>When the session ends if nobody refreshes it until then; null when it has ended already.</summary>
    Task<DateTimeOffset?> FindAsync(Caller caller, CancellationToken cancellationToken);
}
