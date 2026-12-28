using System.Globalization;
using StackExchange.Redis;

namespace ChatCore.Platform.Realtime;

internal sealed class ValkeyReceiptCommands(IConnectionMultiplexer valkey) : IReceiptCommands
{
    public async Task<bool> TryAddAsync(
        IReadOnlyCollection<ReceiptCommand> commands, CancellationToken cancellationToken)
    {
        var database = valkey.GetDatabase();
        try
        {
            // Sent together, without waiting for each answer (CG-56).
            await Task.WhenAll(commands.Select(command => database.StreamAddAsync(
                    ReceiptCommands.Stream,
                    ToEntry(command),
                    maxLength: ReceiptCommands.MaxStreamLength,
                    useApproximateMaxLength: true)))
                .WaitAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            return false;
        }
    }

    private static NameValueEntry[] ToEntry(ReceiptCommand command)
    {
        var fields = new List<NameValueEntry>
        {
            new(ReceiptCommands.UserField, command.UserId.ToString()),
            new(ReceiptCommands.DeviceField, command.DeviceId.ToString()),
            new(ReceiptCommands.ConversationField, command.ConversationId.ToString()),
            new(ReceiptCommands.AtField, command.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
        };
        if (command.DeliveredSeq is { } delivered)
        {
            fields.Add(new(ReceiptCommands.DeliveredField, delivered));
        }

        if (command.ReadSeq is { } read)
        {
            fields.Add(new(ReceiptCommands.ReadField, read));
        }

        return [.. fields];
    }
}
