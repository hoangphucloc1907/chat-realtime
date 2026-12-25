using ChatCore.Messaging.Contracts;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>The type registry: every registered <see cref="IMessageTypeHandler"/> by its type.</summary>
internal sealed class MessageTypes(IEnumerable<IMessageTypeHandler> handlers)
{
    // Two handlers for one type are a mistake in the registration, which this reports when the process starts.
    private readonly Dictionary<string, IMessageTypeHandler> _handlers = handlers.ToDictionary(handler => handler.Type);

    public IMessageTypeHandler? Find(string type) => _handlers.GetValueOrDefault(type);
}
