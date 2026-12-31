namespace ChatCore.Identity.Application.Ports;

/// <summary>A new picture, or none any more.</summary>
internal sealed record AvatarChange(Guid? AttachmentId);

/// <summary>New values; what is null stays as it is.</summary>
internal sealed record ProfileChange(
    string? DisplayName, AvatarChange? Avatar, string? Locale, bool? IsPresenceHidden, bool? IsPushPreviewEnabled);

internal enum UsernameChange
{
    Changed,

    /// <summary>The user already has this username.</summary>
    Unchanged,

    /// <summary>By somebody else, or held for its previous owner.</summary>
    Taken,

    /// <summary>The last change is not long enough ago.</summary>
    TooEarly,

    /// <summary>The account does not exist or is not active any more.</summary>
    NoAccount,
}

/// <param name="Result">What happened.</param>
/// <param name="Account">The account afterwards; null if nothing was stored.</param>
/// <param name="Wait">How long until the next change is possible, for <see cref="UsernameChange.TooEarly"/>.</param>
internal sealed record UsernameOutcome(UsernameChange Result, OwnAccount? Account = null, TimeSpan Wait = default);

/// <summary>The profile of an active account. Changes that concern others are announced in the same transaction (EVT-003).</summary>
internal interface IProfileStore
{
    /// <summary>Null when the account does not exist or is not active.</summary>
    Task<OwnAccount?> FindAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>The account afterwards; null when it does not exist or is not active.</summary>
    Task<OwnAccount?> UpdateAsync(Guid userId, ProfileChange change, CancellationToken cancellationToken);

    /// <summary>
    /// Applies BR-001, also to requests at the same time: of several people who want one username only one gets it, and of
    /// several changes of one person only one counts. The first username of an account is not a change.
    /// </summary>
    Task<UsernameOutcome> ChangeUsernameAsync(Guid userId, string username, CancellationToken cancellationToken);
}
