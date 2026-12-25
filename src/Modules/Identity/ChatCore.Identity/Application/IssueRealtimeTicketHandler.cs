using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The answer of POST /v1/realtime/tickets.</summary>
internal sealed record RealtimeTicketView(string Ticket, string Url, DateTime ExpiresAt);

/// <summary>A ticket for the session of the caller (ADR-0013 §6, flow F01).</summary>
internal sealed class IssueRealtimeTicketHandler(
    IFeatureFlags flags,
    IRateLimiter limiter,
    ISessionExpiry sessions,
    IRealtimeTicketStore tickets,
    RealtimeOptions options,
    IdentityMetrics metrics,
    TimeProvider time)
{
    public const string Flag = "realtime.tickets";

    public async Task<Result<RealtimeTicketView>> HandleAsync(Caller caller, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        // Per session, so that a client that reconnects in a loop does not keep the other devices of its user out.
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.RealtimeTicketPerSession, caller.SessionId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            metrics.CountRealtimeTicket("rate_limited");
            return Failure.RateLimited(decision.RetryAfter);
        }

        // A connection outlives the access token, so the list in Valkey is not enough here: it can have been lost.
        if (await sessions.FindAsync(caller, cancellationToken) is not { } sessionExpiresAt)
        {
            metrics.CountRealtimeTicket("session_ended");
            return ReadProfileHandler.NoAccount;
        }

        // Before storing it, so that the client never takes it for valid longer than it is.
        var expiresAt = (time.GetUtcNow() + RealtimeTicket.Lifetime).UtcDateTime;
        var ticket = RealtimeTicket.Create();
        if (!await tickets.TryAddAsync(ticket, caller, sessionExpiresAt, cancellationToken))
        {
            metrics.CountRealtimeTicket("unavailable");
            return new Failure(
                FailureKind.Unavailable, "realtime.unavailable", "There are no realtime connections at the moment.");
        }

        metrics.CountRealtimeTicket("issued");
        return new RealtimeTicketView(ticket.Value, options.RealtimeUrl, expiresAt);
    }
}
