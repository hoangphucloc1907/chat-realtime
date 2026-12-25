namespace ChatCore.Analytics.Application.Ports;

internal interface ISenderActivityStore
{
    /// <summary>
    /// Records that a person wrote in a conversation at this time (UTC). The result does not depend on the order of the
    /// calls, and repeating one changes nothing.
    /// </summary>
    Task RecordAsync(
        Guid workspaceId, Guid conversationId, Guid senderId, DateTime sentAt, CancellationToken cancellationToken);
}
