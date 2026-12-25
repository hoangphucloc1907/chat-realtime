using System.Data.Common;
using ChatCore.Platform.Events;

namespace ChatCore.Platform.Outbox;

/// <param name="Type">A name of events-catalog §2.</param>
/// <param name="AggregateId">The subject of the event, for example the conversation.</param>
/// <param name="WorkspaceId">The workspace of the aggregate.</param>
/// <param name="Data">The payload described by the schema of the type.</param>
public sealed record OutboxEvent(EventType Type, Guid AggregateId, Guid WorkspaceId, object Data);

/// <summary>Port OutboxWriter (ADR-0014): the only way to publish a domain event.</summary>
public interface IOutboxWriter
{
    /// <summary>
    /// Adds the event to the transaction of the change it describes: both are stored, or neither. Publishing happens
    /// later, in the worker.
    /// </summary>
    Task AddAsync(OutboxEvent outboxEvent, DbTransaction transaction, CancellationToken cancellationToken);
}
