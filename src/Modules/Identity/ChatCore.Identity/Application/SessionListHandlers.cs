using System.Text.Json.Serialization;
using ChatCore.Identity.Application.Ports;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The schema Session of openapi.yaml, without the location (OQ-036).</summary>
internal sealed record SessionView(
    Guid Id,
    string DeviceName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UserAgent,
    DateTime CreatedAt,
    DateTime LastSeenAt,
    bool Current);

internal sealed record SessionListView(IReadOnlyList<SessionView> Items);

/// <summary>The devices that are signed in (FR-007, flow F16).</summary>
internal sealed class ListSessionsHandler(IFeatureFlags flags, ISessionList sessions)
{
    public const string Flag = "accounts.sessions";

    public async Task<Result<SessionListView>> HandleAsync(Caller caller, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        var found = await sessions.ListAsync(caller.UserId, cancellationToken);
        return new SessionListView(
        [
            .. found
                .OrderByDescending(session => session.Id == caller.SessionId)
                .ThenByDescending(session => session.LastSeenAt)
                .Select(session => new SessionView(
                    session.Id,
                    session.DeviceName,
                    session.UserAgent,
                    session.CreatedAt,
                    session.LastSeenAt,
                    session.Id == caller.SessionId)),
        ]);
    }
}

/// <summary>
/// Signs other devices out (FR-008, flow F16). It does not stop when the client goes away: whoever has noticed a stranger
/// in the list must not have to wait for the answer.
/// </summary>
internal sealed class RemoteSignOutHandler(IFeatureFlags flags, ISessionList sessions, IRevokedSessions revoked)
{
    /// <summary>Null when the session has ended, now or before.</summary>
    public async Task<Failure?> EndAsync(Caller caller, Guid session, RequestOrigin origin) =>
        await flags.IsEnabledAsync(ListSessionsHandler.Flag, CancellationToken.None)
            ? await PublishAsync(await sessions.EndAsync(
                caller.UserId, caller.SessionId, session, origin, CancellationToken.None))
            : Failure.NotFound;

    /// <summary>Null when only the session of the request is left.</summary>
    public async Task<Failure?> EndOthersAsync(Caller caller, RequestOrigin origin) =>
        await flags.IsEnabledAsync(ListSessionsHandler.Flag, CancellationToken.None)
            ? await PublishAsync(await sessions.EndOthersAsync(
                caller.UserId, caller.SessionId, origin, CancellationToken.None))
            : Failure.NotFound;

    /// <summary>After the commit, so that REST refuses the sessions at once.</summary>
    private async Task<Failure?> PublishAsync(RemoteSignOut outcome)
    {
        await revoked.AddAsync([.. outcome.Ended.Select(session => session.SessionId)], CancellationToken.None);
        return outcome.Result switch
        {
            RemoteSignOutResult.NotFound => Failure.NotFound,
            RemoteSignOutResult.CallerEnded => ReadProfileHandler.NoAccount,
            _ => null,
        };
    }
}
