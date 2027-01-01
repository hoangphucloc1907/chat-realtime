using System.Text.Json;
using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application.Ports;

/// <summary>Changes of the files in stored messages.</summary>
internal interface IMessageAttachmentStore
{
    /// <summary>
    /// Stores what is known now about the file of a message, with the next mod_seq of the conversation. When nothing is
    /// different, or the file was refused or gone already, nothing changes. Returns the message as it is now; null when
    /// there is none with this file, or it was recalled.
    /// </summary>
    Task<Message?> SetAttachmentAsync(
        Guid conversationId, long seq, Guid attachmentId, JsonElement info, CancellationToken cancellationToken);
}
