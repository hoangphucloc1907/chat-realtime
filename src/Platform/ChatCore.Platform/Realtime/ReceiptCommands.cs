namespace ChatCore.Platform.Realtime;

/// <summary>
/// The stream through which the gateway and the api hand reports about delivered and read messages to the worker
/// (ADR-0010; <c>ReceiptCommand</c> in asyncapi.yaml). Realtime and Messaging both write it, and neither references the
/// other.
/// </summary>
public static class ReceiptCommands
{
    /// <summary>Of the feature flag: for the gateway and the worker, which read it at startup.</summary>
    public const string FlagKey = "Features:" + Flag;

    public const string Flag = "messaging.receipts";

    public const string Stream = "cmd:receipts";

    /// <summary>Only while no worker runs: a worker deletes what it has applied (data-model §4).</summary>
    public const int MaxStreamLength = 1_000_000;

    /// <summary>The largest seq in the contract, which is the largest integer of JavaScript.</summary>
    public const long MaxSeq = 9_007_199_254_740_991;

    public const string UserField = "user_id";

    public const string DeviceField = "device_id";

    public const string ConversationField = "conversation_id";

    public const string DeliveredField = "delivered_seq";

    public const string ReadField = "read_seq";

    public const string AtField = "at";
}

/// <summary>A device has received or read a conversation up to a message. Not checked against anything yet.</summary>
public sealed record ReceiptCommand(
    Guid UserId, Guid DeviceId, Guid ConversationId, long? DeliveredSeq, long? ReadSeq, DateTimeOffset At);

/// <summary>
/// Port: hands reports to the worker. What is on the stream may still get lost with Valkey, and then the client reports
/// again with the next message it reads (FM-23).
/// </summary>
public interface IReceiptCommands
{
    /// <summary>False when the stream cannot be reached; some of the reports may be on it all the same.</summary>
    Task<bool> TryAddAsync(IReadOnlyCollection<ReceiptCommand> commands, CancellationToken cancellationToken);
}
