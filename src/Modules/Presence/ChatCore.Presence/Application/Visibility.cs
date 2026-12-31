using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Presence.Application.Ports;

namespace ChatCore.Presence.Application;

/// <summary>Decides who may see whom (BR-016) and fills the cache of the gateways. In the worker, which may ask the others.</summary>
internal sealed class Visibility(
    IVisibilityCache cache, IHiddenPeople hidden, IMembershipQuery members, ILastSeenStore lastSeen)
{
    private const int MaxAttempts = 10;

    /// <param name="userId">The person.</param>
    /// <param name="isViewer">Whether to look up whom they may see as well.</param>
    /// <param name="hereAt">A moment at which they were certainly here, when they have just changed whether they hide.</param>
    /// <param name="cancellationToken">Ends the work.</param>
    public async Task RefreshAsync(
        Guid userId, bool isViewer, DateTimeOffset? hereAt, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var version = await cache.ReadVersionAsync(userId);
            var isHiding = (await hidden.FindAsync([userId], cancellationToken)).Contains(userId);
            var visible = !isViewer ? null : isHiding ? [] : await FindVisibleAsync(userId, cancellationToken);
            if (!isHiding)
            {
                // Whoever shows the status again was here to do so. Told instead of an earlier time, at which they hid.
                await cache.StoreLastSeenAsync(
                    userId, hereAt ?? await lastSeen.FindAsync(userId, cancellationToken), isUnsaved: hereAt is not null);
            }

            if (await cache.TryStoreAsync(userId, version, isHiding, visible))
            {
                return;
            }
        }

        throw new InvalidOperationException("The rights change faster than they can be looked up.");
    }

    /// <summary>
    /// The one place that decides whom somebody may see, apart from hiding, which is a key of its own because it takes
    /// effect for everybody at once. Blocking (BR-018, STORY-0901) removes people here.
    /// </summary>
    private Task<IReadOnlyCollection<Guid>> FindVisibleAsync(Guid userId, CancellationToken cancellationToken) =>
        members.FindPeopleSharingAsync(userId, cancellationToken);
}
