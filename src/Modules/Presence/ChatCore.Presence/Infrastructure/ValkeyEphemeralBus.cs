using ChatCore.Presence.Application.Ports;
using StackExchange.Redis;

namespace ChatCore.Presence.Infrastructure;

internal sealed class ValkeyEphemeralBus(IConnectionMultiplexer valkey) : IEphemeralBus
{
    public Task SubscribeAsync(string channel, Action<string> receive) =>
        valkey.GetSubscriber().SubscribeAsync(RedisChannel.Literal(channel), (_, message) => receive(message.ToString()));

    public Task UnsubscribeAsync(string channel) =>
        valkey.GetSubscriber().UnsubscribeAsync(RedisChannel.Literal(channel));
}
