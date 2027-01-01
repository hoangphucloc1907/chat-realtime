namespace ChatCore.Messaging.Application.Ports;

/// <summary>
/// Until when a conversation is muted. <paramref name="For"/> counts from the moment of the change by the clock of the
/// database, so the clock of a device does not matter; <paramref name="Until"/> is a moment, where the largest one means
/// "until turned on again". Without both it is not muted.
/// </summary>
internal sealed record MuteChange(TimeSpan? For, DateTimeOffset? Until);

/// <summary>What a member has set for themselves. Nobody else learns of it.</summary>
internal interface IConversationSettingsStore
{
    /// <summary>
    /// False when the person is no current member of an active conversation of the workspace. It touches only the own row
    /// of the member, not the conversation, so nobody who sends a message waits for it.
    /// </summary>
    Task<bool> MuteAsync(
        Guid workspaceId, Guid conversationId, Guid userId, MuteChange change, CancellationToken cancellationToken);
}
