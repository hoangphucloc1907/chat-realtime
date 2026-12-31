using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Domain;

namespace ChatCore.Presence.Application;

internal sealed class PresenceQuery(IActivityStore store, TimeProvider time) : IPresenceQuery
{
    public async Task<IReadOnlySet<Guid>> FindActiveAsync(IReadOnlyCollection<Guid> userIds)
    {
        var latest = await store.ReadLatestAsync(userIds);
        var now = time.GetUtcNow();
        return latest.Where(each => PresenceRules.IsActive(each.Value, now)).Select(each => each.Key).ToHashSet();
    }
}
