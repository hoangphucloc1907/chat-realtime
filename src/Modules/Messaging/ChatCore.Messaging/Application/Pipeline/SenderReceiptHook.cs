using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Realtime;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Whoever writes has read what came before: the transaction of the message has moved their pointers already (BR-013). In a
/// group of up to 50 people everybody sees that from the message itself. In a larger one the authors get only numbers, so
/// the worker has to count again (BR-015). Best effort: the next reader brings the right numbers, too.
/// </summary>
internal sealed class SenderReceiptHook(IReceiptCommands receipts, TimeProvider time) : IAfterPersistHook
{
    public async ValueTask OnAfterPersistAsync(PersistedMessage message, CancellationToken cancellationToken) =>
        await receipts.TryAddAsync(
            [new ReceiptCommand(
                message.SenderId,
                message.SenderDeviceId,
                message.ConversationId,
                message.Seq,
                message.Seq,
                time.GetUtcNow())],
            cancellationToken);
}
