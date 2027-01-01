using ChatCore.Platform.Identity;

namespace ChatCore.Messaging.Contracts;

/// <summary>Where a message is.</summary>
public readonly record struct MessagePlace(Guid ConversationId, long Seq);

/// <summary>Who may read which message, for other modules (ADR-0002). For the api.</summary>
public interface IMessageAccess
{
    /// <summary>
    /// Those of these messages that the person may read now (INV-13): inside their read window, also after they have left,
    /// in a conversation that is not archived, and not recalled.
    /// </summary>
    Task<IReadOnlySet<MessagePlace>> FindReadableAsync(
        Caller reader, IReadOnlyCollection<MessagePlace> places, CancellationToken cancellationToken);
}

/// <summary>Which messages name a file, for the api and the worker. What is committed is found, however late its event is.</summary>
public interface IAttachmentReferences
{
    /// <summary>The first message that names each of these files. Files that no message names are missing in the result.</summary>
    Task<IReadOnlyDictionary<Guid, MessagePlace>> FindAsync(
        IReadOnlyCollection<Guid> attachmentIds, CancellationToken cancellationToken);
}
