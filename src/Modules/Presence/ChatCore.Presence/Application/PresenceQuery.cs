using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Domain;

namespace ChatCore.Presence.Application;

internal sealed class PresenceQuery(IActivityStore store, TimeProvider time) : IPresenceQuery
{
    public async Task<IReadOnlyDictionary<Guid, LastVisible>> FindLastVisibleAsync(IReadOnlyCollection<Guid> userIds)
    {
        var latest = await store.ReadLatestAsync(userIds);
        var now = time.GetUtcNow();
        return latest.ToDictionary(
            each => each.Key, each => new LastVisible(each.Value, PresenceRules.IsActive(each.Value, now)));
    }
}
