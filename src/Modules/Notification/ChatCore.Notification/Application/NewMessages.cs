using ChatCore.Messaging.Contracts;
using ChatCore.Notification.Application.Ports;
using ChatCore.Notification.Domain;
using ChatCore.Platform.Events;

namespace ChatCore.Notification.Application;

/// <summary>
/// A message is there (EVT-015): notes who may have to be told. Quick, whatever the push services do, so it holds up
/// neither its stream nor the other consumers (ADR-0032); <see cref="PushDispatcher"/> does the rest.
/// </summary>
internal sealed class NewMessages(
    IMembershipQuery members, IPendingPushes pending, TimeProvider time) : IEventConsumer<MessageCreatedV1>
{
    public const string Name = "notification";

    /// <summary>Events such as "has left the group" are no messages that somebody waits for.</summary>
    private const string SystemTypes = "system.";

    public async Task HandleAsync(CloudEvent<MessageCreatedV1> received, CancellationToken cancellationToken)
    {
        var message = received.Data;
        var now = time.GetUtcNow();
        if (message.Type.StartsWith(SystemTypes, StringComparison.Ordinal) || now - message.CreatedAt > PushRules.Lifetime)
        {
            return;
        }

        var people = await members.FindMembersAsync(message.ConversationId, cancellationToken);
        await pending.NoteAsync(
            message.ConversationId, [.. people.Where(person => person != message.SenderId)], now, cancellationToken);
    }
}

/// <summary>
/// While the flag is off. The events are confirmed all the same: a push that comes days later helps nobody, and events that
/// wait would fill Valkey (ADR-0032).
/// </summary>
internal sealed class IgnoredMessages : IEventConsumer<MessageCreatedV1>
{
    public Task HandleAsync(CloudEvent<MessageCreatedV1> received, CancellationToken cancellationToken) => Task.CompletedTask;
}
