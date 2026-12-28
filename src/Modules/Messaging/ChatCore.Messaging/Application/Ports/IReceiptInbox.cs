using ChatCore.Platform.Realtime;

namespace ChatCore.Messaging.Application.Ports;

/// <param name="Ids">Of all entries, also those that could not be read.</param>
/// <param name="Commands">In the order in which they came.</param>
/// <param name="IsRepeated">Read before, by this process or one that is gone, and never acknowledged.</param>
internal sealed record ReceiptBatch(
    IReadOnlyList<string> Ids, IReadOnlyList<ReceiptCommand> Commands, bool IsRepeated);

/// <summary>Port: what the gateways and the api have reported. Several workers share it; each entry goes to one of them.</summary>
internal interface IReceiptInbox
{
    /// <summary>
    /// Waits a moment for the first entry and returns up to <paramref name="limit"/> that are there; empty when none came. A
    /// batch that was not acknowledged comes again.
    /// </summary>
    Task<ReceiptBatch> ReadAsync(int limit, CancellationToken cancellationToken);

    Task AcknowledgeAsync(ReceiptBatch batch, CancellationToken cancellationToken);
}
