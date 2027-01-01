namespace ChatCore.Identity.Contracts;

/// <param name="Locale"><c>vi</c> or <c>en</c>.</param>
/// <param name="QuotesMessages">Whether a notification may say what is in a message (FR-082).</param>
public sealed record NotificationProfile(string Locale, bool QuotesMessages);

/// <summary>What notifications need to know about people. For the worker role.</summary>
public interface INotificationProfiles
{
    /// <summary>Without accounts that nobody can use: suspended, being deleted or deleted.</summary>
    Task<IReadOnlyDictionary<Guid, NotificationProfile>> FindAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>
    /// Those of these sessions that have ended, also by running out, which leaves no event. Their browsers must not show
    /// anything of the person any more.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindEndedSessionsAsync(
        IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken);
}
