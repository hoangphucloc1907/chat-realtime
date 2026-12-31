namespace ChatCore.Presence.Application.Ports;

/// <summary>When the page was visible last on a device.</summary>
internal readonly record struct VisiblePage(Guid UserId, Guid DeviceId, DateTimeOffset At);

/// <summary>Port ActivityStore: on which device a page was visible lately (BR-020), shared by all gateways.</summary>
internal interface IActivityStore
{
    /// <summary>Notes these times. A later one that is there already stays, whichever gateway has written it.</summary>
    Task SaveAsync(IReadOnlyCollection<VisiblePage> pages);

    /// <summary>The latest time of each person on any device. Without those about whom nothing is known.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadLatestAsync(IReadOnlyCollection<Guid> userIds);
}
