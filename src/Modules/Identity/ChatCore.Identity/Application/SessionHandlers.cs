using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>A new access token for the refresh token of the cookie (ADR-0013 §3, ADR-0030).</summary>
internal sealed class RefreshHandler(
    ISessionStore sessions, IAccessTokenIssuer accessTokens, IRevokedSessions revoked, IdentityMetrics metrics)
{
    public async Task<Result<SignedIn>> HandleAsync(
        string? cookie, RequestOrigin origin, CancellationToken cancellationToken)
    {
        if (RefreshToken.Parse(cookie) is not { } token)
        {
            return SignInAgain();
        }

        var outcome = await sessions.RefreshAsync(token, origin, cancellationToken);
        await EndedSessions.PublishAsync(outcome.Ended, revoked, metrics);
        return outcome.Session is { } session
            ? SignedIn.From(session, accessTokens)
            : SignInAgain();
    }

    /// <summary>The same for every reason: whoever has a stolen token does not learn that it was noticed.</summary>
    private static Failure SignInAgain() =>
        new(FailureKind.Unauthenticated, "auth.session_ended", "The session has ended. Sign in again.");
}

/// <summary>
/// Signing out (FR-004, flow F16). It does not stop when the client goes away: people leave the page right after the click.
/// </summary>
internal sealed class SignOutHandler(ISessionStore sessions, IRevokedSessions revoked, IdentityMetrics metrics)
{
    /// <param name="session">The session of the access token; null without a valid one.</param>
    /// <param name="cookie">The refresh token. It counts too, because the client loses it by signing out.</param>
    /// <param name="origin">Where the request came from.</param>
    public async Task HandleAsync(Guid? session, string? cookie, RequestOrigin origin) =>
        await EndedSessions.PublishAsync(
            await sessions.SignOutAsync(session, RefreshToken.Parse(cookie), origin, CancellationToken.None),
            revoked,
            metrics);
}

file static class EndedSessions
{
    /// <summary>After the commit, so it no longer depends on the client waiting for the answer (CG-31).</summary>
    public static Task PublishAsync(IReadOnlyList<EndedSession> ended, IRevokedSessions revoked, IdentityMetrics metrics)
    {
        foreach (var _ in ended.Where(session => session.Reason is SessionRevocation.ReuseDetected))
        {
            metrics.CountRefreshReuse();
        }

        return revoked.AddAsync([.. ended.Select(session => session.SessionId)], CancellationToken.None);
    }
}
