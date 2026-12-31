using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Events;
using ChatCore.Presence.Application.Ports;

namespace ChatCore.Presence.Application;

/// <summary>
/// The consumer presence-acl (events-catalog §3). Changes of the members only make the gateways ask again, and only for
/// those who are looking at somebody. Events that come twice or in another order do no harm, because the answer is always
/// what is stored now.
/// </summary>
internal sealed class PresenceAcl(IVisibilityCache cache, Visibility visibility, IMembershipQuery members)
    : IEventConsumer<ConversationCreatedV1>,
        IEventConsumer<MemberAddedV1>,
        IEventConsumer<MemberRemovedV1>,
        IEventConsumer<UserProfileUpdatedV1>
{
    public const string Name = "presence-acl";
    private const string HidingField = "presence_hidden";

    public Task HandleAsync(CloudEvent<ConversationCreatedV1> received, CancellationToken cancellationToken) =>
        ForgetMembersAsync(received.Data.ConversationId, received.Data.MemberIds, cancellationToken);

    public Task HandleAsync(CloudEvent<MemberAddedV1> received, CancellationToken cancellationToken) =>
        ForgetMembersAsync(received.Data.ConversationId, received.Data.UserIds, cancellationToken);

    public Task HandleAsync(CloudEvent<MemberRemovedV1> received, CancellationToken cancellationToken) =>
        ForgetMembersAsync(received.Data.ConversationId, [received.Data.UserId], cancellationToken);

    public async Task HandleAsync(CloudEvent<UserProfileUpdatedV1> received, CancellationToken cancellationToken)
    {
        if (!received.Data.Changed.Contains(HidingField))
        {
            return;
        }

        // Forgotten first: if the next step fails, nothing more is told about this person until it succeeds.
        await cache.ForgetAsync([received.Data.UserId], withHiding: true);
        await visibility.RefreshAsync(
            received.Data.UserId, isViewer: false, new DateTimeOffset(received.Time.ToUniversalTime()), cancellationToken);
    }

    /// <param name="conversationId">Its current members are concerned,</param>
    /// <param name="others">and these, who may have left again.</param>
    /// <param name="cancellationToken">Ends the work.</param>
    private async Task ForgetMembersAsync(
        Guid conversationId, IReadOnlyCollection<Guid> others, CancellationToken cancellationToken)
    {
        var people = await members.FindMembersAsync(conversationId, cancellationToken);
        await cache.ForgetAsync([.. people.Union(others)], withHiding: false);
    }
}
