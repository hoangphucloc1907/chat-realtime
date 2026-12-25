using System.Text.Json.Serialization;
using ChatCore.Identity.Application.Ports;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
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

/// <summary>Whether a request about the sessions may go on.</summary>
internal sealed class SessionListAccess(IFeatureFlags flags, IRateLimiter limiter)
{
    public const string Flag = "accounts.sessions";

    /// <summary>
    /// Null when it may. The limit is per session: whoever has a stolen one must not be able to use up the limit of the
    /// owner, who wants to end it.
    /// </summary>
    public async Task<Failure?> CheckAsync(Caller caller, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.ManageSessionsPerSession, caller.SessionId)], cancellationToken);
        return decision.IsAllowed ? null : Failure.RateLimited(decision.RetryAfter);
    }
}

/// <summary>The devices that are signed in (FR-007, flow F16).</summary>
internal sealed class ListSessionsHandler(SessionListAccess access, ISessionList sessions)
{
    public async Task<Result<SessionListView>> HandleAsync(Caller caller, CancellationToken cancellationToken)
    {
        if (await access.CheckAsync(caller, cancellationToken) is { } refused)
        {
            return refused;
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
internal sealed class RemoteSignOutHandler(
    SessionListAccess access, ISessionList sessions, IRevokedSessions revoked)
{
    /// <summary>Null when the session has ended, now or before.</summary>
    public async Task<Failure?> EndAsync(Caller caller, Guid session, RequestOrigin origin)
    {
        if (await access.CheckAsync(caller, CancellationToken.None) is { } refused)
        {
            return refused;
        }

        var outcome = await sessions.EndAsync(
            caller.UserId, caller.SessionId, session, origin, CancellationToken.None);
        // Also when it had ended before: the list may have been out of reach then, and the owner tries again.
        return await PublishAsync(outcome.Result, outcome.Result is RemoteSignOutResult.Done ? [session] : []);
    }

    /// <summary>Null when only the session of the request is left.</summary>
    public async Task<Failure?> EndOthersAsync(Caller caller, RequestOrigin origin)
    {
        if (await access.CheckAsync(caller, CancellationToken.None) is { } refused)
        {
            return refused;
        }

        var outcome = await sessions.EndOthersAsync(caller.UserId, caller.SessionId, origin, CancellationToken.None);
        return await PublishAsync(outcome.Result, [.. outcome.Ended.Select(session => session.SessionId)]);
    }

    /// <summary>After the commit, so that REST refuses the sessions at once.</summary>
    private async Task<Failure?> PublishAsync(RemoteSignOutResult result, IReadOnlyCollection<Guid> ended)
    {
        await revoked.AddAsync(ended, CancellationToken.None);
        return result switch
        {
            RemoteSignOutResult.NotFound => Failure.NotFound,
            RemoteSignOutResult.CallerEnded => ReadProfileHandler.NoAccount,
            _ => null,
        };
    }
}
