using System.Text.Json;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Takes a system message about a change to a conversation through the extension points of the send pipeline. The use
/// case stores it, in the transaction of the change (INV-22).
/// </summary>
internal sealed class SystemMessages(
    BeforePersistPipeline beforePersist, AfterPersistDispatcher afterPersist, TimeProvider time)
{
    private static readonly JsonElement _noMetadata = JsonDocument.Parse("{}").RootElement;

    /// <summary>Before the transaction: a hook may take a while (ADR-0007).</summary>
    public Task<Result<MessageDraft>> PrepareAsync(
        Caller actor, Guid conversationId, string type, JsonElement content, CancellationToken cancellationToken) =>
        beforePersist.RunAsync(
            new MessageDraft(conversationId, UuidV7.Create(time), type, content, _noMetadata, Fallback: ""),
            new SendContext(actor, PrincipalKinds.System),
            cancellationToken);

    /// <summary>After the commit.</summary>
    public void Deliver(Message message, DateTimeOffset receivedAt) => afterPersist.Enqueue(new PersistedMessage(
        message.Id,
        message.ConversationId,
        message.Seq,
        message.SenderId,
        // No device is left out: the answer to the request does not contain the message.
        SenderDeviceId: Guid.Empty,
        ClientMsgId: null,
        message.Type,
        message.Content!.Value,
        message.Metadata,
        message.Fallback!,
        message.CreatedAt,
        receivedAt));
}
