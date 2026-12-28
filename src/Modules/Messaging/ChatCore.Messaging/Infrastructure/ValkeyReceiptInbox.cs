using System.Globalization;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Data;
using ChatCore.Platform.Realtime;
using StackExchange.Redis;

namespace ChatCore.Messaging.Infrastructure;

/// <summary>
/// The consumer group <c>receipts</c> of the stream <see cref="ReceiptCommands.Stream"/>. Not a consumer of events
/// (ADR-0014): reports are no events, are read in large batches, and one that fails is never set aside. Has a connection of
/// its own, because XREADGROUP BLOCK holds it up.
/// </summary>
internal sealed class ValkeyReceiptInbox(ValkeyConnections connections, TimeProvider time)
    : IReceiptInbox, IAsyncDisposable
{
    /// <summary>The consumer group (RB-08).</summary>
    public const string Group = "receipts";

    private const int BlockMilliseconds = 1_000;

    // A batch takes milliseconds. Whoever holds one for this long is gone.
    private const int AbandonedMilliseconds = 30_000;
    private static readonly TimeSpan _searchInterval = TimeSpan.FromSeconds(10);
    private readonly string _consumer = Guid.CreateVersion7(time.GetUtcNow()).ToString();
    private readonly Lazy<IConnectionMultiplexer> _connection = new(() => connections.Connect(configuration =>
    {
        configuration.ClientName = "receipts";
        configuration.AsyncTimeout = 10_000;
        configuration.Protocol = RedisProtocol.Resp2; // Fixes the shape of the replies parsed below.
    }));

    private bool _isReady;
    private bool _hasOpenBatch;
    private DateTimeOffset _nextSearch;

    public async Task<ReceiptBatch> ReadAsync(int limit, CancellationToken cancellationToken)
    {
        var database = _connection.Value.GetDatabase();
        try
        {
            if (!_isReady)
            {
                await CreateGroupAsync(database).WaitAsync(cancellationToken);
                _isReady = true;
            }

            if (_hasOpenBatch)
            {
                // "0" instead of ">": what this consumer has read and not acknowledged.
                var own = await ReadAsync(database, limit, "0", cancellationToken);
                if (own.Length > 0)
                {
                    return ToBatch(own, isRepeated: true);
                }

                _hasOpenBatch = false;
            }

            if (time.GetUtcNow() >= _nextSearch)
            {
                var abandoned = (RedisResult[])(await database.ExecuteAsync(
                        "XAUTOCLAIM", (RedisKey)ReceiptCommands.Stream, Group, _consumer, AbandonedMilliseconds, "0-0",
                        "COUNT", limit)
                    .WaitAsync(cancellationToken))[1]!;
                if (abandoned.Length > 0)
                {
                    _hasOpenBatch = true;
                    return ToBatch(abandoned, isRepeated: true);
                }

                _nextSearch = time.GetUtcNow() + _searchInterval;
            }

            var entries = await ReadAsync(database, limit, ">", cancellationToken);
            _hasOpenBatch = entries.Length > 0;
            return ToBatch(entries, isRepeated: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Among others NOGROUP: Valkey has lost the group or the stream (FM-23). An answer that was lost may have
            // contained entries.
            _isReady = false;
            _hasOpenBatch = true;
            throw;
        }
    }

    public async Task AcknowledgeAsync(ReceiptBatch batch, CancellationToken cancellationToken)
    {
        var database = _connection.Value.GetDatabase();
        RedisValue[] ids = [.. batch.Ids.Select(id => (RedisValue)id)];
        // Deleted as well: nobody else reads them, and who has read what and when is not kept longer than needed.
        await Task.WhenAll(
                database.StreamAcknowledgeAsync(ReceiptCommands.Stream, Group, ids),
                database.StreamDeleteAsync(ReceiptCommands.Stream, ids))
            .WaitAsync(cancellationToken);
        _hasOpenBatch = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection.IsValueCreated)
        {
            await _connection.Value.DisposeAsync();
        }
    }

    private static async Task CreateGroupAsync(IDatabase database)
    {
        try
        {
            // From the beginning of the stream: what is there has not been applied, or does no harm.
            await database.StreamCreateConsumerGroupAsync(ReceiptCommands.Stream, Group, "0-0", createStream: true);
        }
        catch (RedisServerException exception) when (
            exception.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
        {
            // It exists already.
        }
    }

    // [[stream, [[id, [field, value, ...]], ...]]], or null when the time ran out. BLOCK has no effect on "0".
    private async Task<RedisResult[]> ReadAsync(
        IDatabase database, int limit, string from, CancellationToken cancellationToken)
    {
        var reply = await database.ExecuteAsync(
                "XREADGROUP", "GROUP", Group, _consumer, "COUNT", limit, "BLOCK", BlockMilliseconds,
                "STREAMS", (RedisKey)ReceiptCommands.Stream, from)
            .WaitAsync(cancellationToken);
        return reply.IsNull ? [] : (RedisResult[])reply[0][1]!;
    }

    private static ReceiptBatch ToBatch(RedisResult[] entries, bool isRepeated) => new(
        [.. entries.Select(entry => entry[0].ToString())],
        [.. entries.Select(entry => Parse(entry[1])).OfType<ReceiptCommand>()],
        isRepeated);

    /// <summary>
    /// Null for an entry that was cut off the stream meanwhile, or that is not as in the contract. Both are acknowledged:
    /// trying again would not help.
    /// </summary>
    private static ReceiptCommand? Parse(RedisResult entry)
    {
        if (entry.IsNull)
        {
            return null;
        }

        var fields = ((RedisValue[])entry!).Chunk(2).ToDictionary(pair => pair[0].ToString(), pair => pair[1].ToString());
        return Guid.TryParse(Find(ReceiptCommands.UserField), out var user)
            && Guid.TryParse(Find(ReceiptCommands.ConversationField), out var conversation)
            && DateTimeOffset.TryParse(
                Find(ReceiptCommands.AtField), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? new ReceiptCommand(
                    user,
                    Guid.TryParse(Find(ReceiptCommands.DeviceField), out var device) ? device : Guid.Empty,
                    conversation,
                    ReadSeq(ReceiptCommands.DeliveredField),
                    ReadSeq(ReceiptCommands.ReadField),
                    at)
                : null;

        string? Find(string field) => fields.GetValueOrDefault(field);

        long? ReadSeq(string field) =>
            long.TryParse(Find(field), NumberStyles.None, CultureInfo.InvariantCulture, out var seq) ? seq : null;
    }
}
