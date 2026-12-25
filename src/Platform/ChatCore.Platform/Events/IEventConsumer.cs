using System.Text.Json;
using ChatCore.Platform.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ChatCore.Platform.Events;

/// <summary>
/// Reacts to one type of domain event (extensibility §2.3). Events arrive at least once and in no guaranteed order. The
/// framework skips an event this consumer has completed, but after a crash halfway the event comes again, so the work
/// itself must be safe to repeat. An exception means "try again later".
/// </summary>
public interface IEventConsumer<TData>
{
    Task HandleAsync(CloudEvent<TData> received, CancellationToken cancellationToken);
}

/// <summary>The event types of one consumer group.</summary>
public sealed class EventSubscriptions<TConsumer>
    where TConsumer : class
{
    internal Dictionary<string, Func<TConsumer, CloudEvent<JsonElement>, CancellationToken, Task>> ByType { get; } = [];

    /// <summary>The consumer must implement <see cref="IEventConsumer{TData}"/> for this payload.</summary>
    public EventSubscriptions<TConsumer> On<TData>(string eventType)
    {
        var type = EventType.Parse(eventType);
        ByType.Add(type.Name, (consumer, received, cancellationToken) =>
            ((IEventConsumer<TData>)(object)consumer).HandleAsync(
                new CloudEvent<TData>
                {
                    SpecVersion = received.SpecVersion,
                    Id = received.Id,
                    Source = received.Source,
                    Type = received.Type,
                    Subject = received.Subject,
                    Time = received.Time,
                    DataContentType = received.DataContentType,
                    DataSchema = received.DataSchema,
                    WorkspaceId = received.WorkspaceId,
                    TraceParent = received.TraceParent,
                    Data = received.Data.Deserialize<TData>(WireJson.Options)
                        ?? throw new JsonException("The event has no data."),
                },
                cancellationToken));
        return this;
    }
}

public static class EventConsumerRegistration
{
    /// <summary>
    /// Registers a consumer group. <paramref name="name"/> is its name in events-catalog §3 and must never change: it
    /// identifies what the group has already processed. Only for the worker role.
    /// </summary>
    public static IServiceCollection AddEventConsumer<TConsumer>(
        this IServiceCollection services,
        string name,
        Func<IServiceProvider, TConsumer> create,
        Action<EventSubscriptions<TConsumer>> subscribe)
        where TConsumer : class
    {
        ArgumentNullException.ThrowIfNull(subscribe);
        var subscriptions = new EventSubscriptions<TConsumer>();
        subscribe(subscriptions);
        return services.AddSingleton<IHostedService>(provider =>
        {
            var consumer = create(provider);
            return ActivatorUtilities.CreateInstance<ValkeyConsumerGroup>(provider, new ConsumerDefinition(
                name,
                [.. subscriptions.ByType.Keys.Select(type => EventType.Parse(type).Stream).Distinct()],
                subscriptions.ByType.ToDictionary(
                    pair => pair.Key,
                    pair => (EventHandler)((received, cancellationToken) =>
                        pair.Value(consumer, received, cancellationToken)))));
        });
    }
}

internal delegate Task EventHandler(CloudEvent<JsonElement> received, CancellationToken cancellationToken);

internal sealed record ConsumerDefinition(
    string Name, IReadOnlyList<string> Streams, IReadOnlyDictionary<string, EventHandler> Handlers);
