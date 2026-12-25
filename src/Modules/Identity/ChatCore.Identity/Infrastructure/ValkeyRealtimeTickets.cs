using System.Globalization;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// Keys <c>rt:ticket:{hash}</c> (data-model §4): written by the api, used up by a gateway. GETDEL is one command, so of two
/// gateways with the same ticket only one gets the owner. Where development tokens are switched on, which is possible only
/// in Development, they count as tickets too; neither can pass for the other, because a ticket has no dots.
/// </summary>
internal sealed partial class ValkeyRealtimeTickets(
    IConnectionMultiplexer valkey,
    IOptions<DevTokenOptions> devTokens,
    TimeProvider time,
    ILogger<ValkeyRealtimeTickets> logger) : IRealtimeTicketStore, IRealtimeTickets
{
    // Somebody waits for the answer, and without Valkey the client has another way (FM-13).
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(2);

    public async Task<bool> TryAddAsync(
        RealtimeTicket ticket, Caller owner, DateTimeOffset sessionExpiresAt, CancellationToken cancellationToken)
    {
        var value = string.Join(
            '|',
            owner.UserId, owner.SessionId, owner.DeviceId, owner.WorkspaceId, sessionExpiresAt.ToUnixTimeSeconds());
        try
        {
            return await valkey.GetDatabase()
                .StringSetAsync(Key(ticket), value, RealtimeTicket.Lifetime)
                .WaitAsync(_timeout, time, cancellationToken);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            LogNotStored(logger, exception);
            return false;
        }
    }

    public async ValueTask<ConnectionIdentity?> ConsumeAsync(string ticket, CancellationToken cancellationToken)
    {
        if (devTokens.Value.DevTokens && DevToken.TryParse(ticket, out var developer))
        {
            return new ConnectionIdentity(
                developer.UserId, developer.SessionId, developer.DeviceId, developer.WorkspaceId,
                DateTimeOffset.MaxValue);
        }

        if (!RealtimeTicket.TryParse(ticket, out var parsed))
        {
            return null;
        }

        var value = await valkey.GetDatabase().StringGetDeleteAsync(Key(parsed))
            .WaitAsync(_timeout, time, cancellationToken);
        return value.ToString().Split('|') is [var user, var session, var device, var workspace, var expiresAt]
            ? new ConnectionIdentity(
                Guid.Parse(user), Guid.Parse(session), Guid.Parse(device), Guid.Parse(workspace),
                DateTimeOffset.FromUnixTimeSeconds(long.Parse(expiresAt, CultureInfo.InvariantCulture)))
            : null;
    }

    private static RedisKey Key(RealtimeTicket ticket) => $"rt:ticket:{ticket.Hash}";

    [LoggerMessage(LogLevel.Warning, "Valkey did not store a realtime ticket")]
    private static partial void LogNotStored(ILogger logger, Exception exception);
}
