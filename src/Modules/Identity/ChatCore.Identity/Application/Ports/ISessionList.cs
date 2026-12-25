using ChatCore.Platform.Audit;

namespace ChatCore.Identity.Application.Ports;

/// <summary>An active session as its owner sees it.</summary>
/// <param name="Id">The session.</param>
/// <param name="DeviceName">What the client called its device.</param>
/// <param name="UserAgent">Of the last sign-in or refresh.</param>
/// <param name="CreatedAt">When the owner signed in.</param>
/// <param name="LastSeenAt">The last sign-in or refresh.</param>
internal sealed record SessionEntry(
    Guid Id, string DeviceName, string? UserAgent, DateTime CreatedAt, DateTime LastSeenAt);

internal enum RemoteSignOutResult
{
    Done,

    /// <summary>The account has no such session. Nobody learns whether somebody else has it.</summary>
    NotFound,

    /// <summary>The session of the request has ended itself, so it decides nothing any more.</summary>
    CallerEnded,
}

/// <param name="Result">What happened.</param>
/// <param name="Ended">The sessions that this call ended; empty when they had ended before.</param>
internal sealed record RemoteSignOut(RemoteSignOutResult Result, IReadOnlyList<EndedSession> Ended);

/// <summary>
/// The sessions of one account, for its owner. Ending them locks the account first, as signing in and changing the
/// password do: a sign-in at the same moment is either found and ended, or comes afterwards.
/// </summary>
internal interface ISessionList
{
    Task<IReadOnlyList<SessionEntry>> ListAsync(Guid user, CancellationToken cancellationToken);

    /// <param name="user">The owner.</param>
    /// <param name="caller">The session of the request.</param>
    /// <param name="session">The one to end; it may be the same.</param>
    /// <param name="origin">Where the request came from.</param>
    /// <param name="cancellationToken">Only used before the commit.</param>
    Task<RemoteSignOut> EndAsync(
        Guid user, Guid caller, Guid session, RequestOrigin origin, CancellationToken cancellationToken);

    /// <summary>Ends all sessions of the account but the one of the request.</summary>
    Task<RemoteSignOut> EndOthersAsync(
        Guid user, Guid caller, RequestOrigin origin, CancellationToken cancellationToken);
}
