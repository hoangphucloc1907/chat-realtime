using Microsoft.Extensions.Options;

namespace ChatCore.Platform.RateLimiting;

internal sealed class RateLimit
{
    public int Permits { get; set; }

    public int Seconds { get; set; }
}

/// <summary>RateLimits__{scope}__Permits and __Seconds; the defaults are the values of BR-025 and FR-002, and assumptions where the comment says so.</summary>
internal sealed class RateLimitOptions
{
    public const string Section = "RateLimits";

    public RateLimit SendPerUser { get; set; } = new() { Permits = 20, Seconds = 10 };

    public RateLimit SendPerConversation { get; set; } = new() { Permits = 60, Seconds = 10 };

    public RateLimit CreateGroupPerUser { get; set; } = new() { Permits = 10, Seconds = 60 * 60 };

    /// <summary>Assumption. All devices of a user together; a full sync of 1,000 conversations takes 20 pages.</summary>
    public RateLimit SyncPerUser { get; set; } = new() { Permits = 60, Seconds = 10 };

    /// <summary>Per account and whoever tries: a known device, or an address. Only failures count.</summary>
    public RateLimit SignInPerAccount { get; set; } = new() { Permits = 10, Seconds = 15 * 60 };

    /// <summary>Assumption. The same over a day, so that the wait grows for somebody who goes on (FR-003).</summary>
    public RateLimit SignInPerAccountDaily { get; set; } = new() { Permits = 30, Seconds = 24 * 60 * 60 };

    /// <summary>Assumption. Per account, all unknown devices together: against guessing from many addresses.</summary>
    public RateLimit SignInPerAccountFromAnywhere { get; set; } = new() { Permits = 100, Seconds = 15 * 60 };

    public RateLimit SignInPerAddress { get; set; } = new() { Permits = 50, Seconds = 15 * 60 };

    /// <summary>Assumption: enough for several people behind one address, too slow to create accounts in bulk.</summary>
    public RateLimit RegisterPerAddress { get; set; } = new() { Permits = 20, Seconds = 60 * 60 };

    /// <summary>Assumption: far more than people open links; beyond it the page shows the form without the check.</summary>
    public RateLimit CheckVerificationLinkPerAddress { get; set; } = new() { Permits = 60, Seconds = 60 * 60 };

    /// <summary>ASSUMPTION, as for the other link. A client that is refused shows the form without the check.</summary>
    public RateLimit CheckPasswordResetLinkPerAddress { get; set; } = new() { Permits = 60, Seconds = 60 * 60 };

    /// <summary>E-mails with a link, which anybody can cause; beyond it they are left out.</summary>
    public RateLimit VerificationEmailPerUser { get; set; } = new() { Permits = 5, Seconds = 60 * 60 };

    /// <summary>Assumption: enough to find a free username, too slow to try out which ones exist.</summary>
    public RateLimit CompleteRegistrationPerUser { get; set; } = new() { Permits = 30, Seconds = 60 * 60 };

    /// <summary>Assumption. E-mails "someone tried to register", which anybody can cause; beyond it they are left out.</summary>
    public RateLimit RegistrationNoticePerUser { get; set; } = new() { Permits = 3, Seconds = 60 * 60 };

    /// <summary>Assumption: as for the username in a registration.</summary>
    public RateLimit ChangeUsernamePerUser { get; set; } = new() { Permits = 30, Seconds = 60 * 60 };

    /// <summary>Assumption: enough to try out every setting, too slow to fill the outbox with events.</summary>
    public RateLimit UpdateProfilePerUser { get; set; } = new() { Permits = 60, Seconds = 60 * 60 };

    /// <summary>Assumption: a client that reconnects with backoff needs about 8 in the first minute.</summary>
    public RateLimit RealtimeTicketPerSession { get; set; } = new() { Permits = 20, Seconds = 60 };

    /// <summary>Assumption: enough to end 20 sessions one by one, too slow to keep the account locked.</summary>
    public RateLimit ManageSessionsPerSession { get; set; } = new() { Permits = 60, Seconds = 60 };

    public RateLimit LookupUserPerUser { get; set; } = new() { Permits = 30, Seconds = 60 };

    /// <summary>Only new conversations, not opening one that exists.</summary>
    public RateLimit CreateDirectPerUser { get; set; } = new() { Permits = 30, Seconds = 60 * 60 };

    /// <summary>
    /// Assumption: requests for a new conversation, also refused ones, because the answer tells whether an account is active.
    /// </summary>
    public RateLimit CheckPeoplePerUser { get; set; } = new() { Permits = 60, Seconds = 60 };

    /// <summary>Assumption: as for the registration.</summary>
    public RateLimit ForgotPasswordPerAddress { get; set; } = new() { Permits = 20, Seconds = 60 * 60 };

    /// <summary>Assumption: as for the verification e-mail. Anybody can cause them; beyond it they are left out.</summary>
    public RateLimit PasswordResetEmailPerUser { get; set; } = new() { Permits = 5, Seconds = 60 * 60 };

    /// <summary>Assumption: attempts with a valid link, each of which may cost a password hash.</summary>
    public RateLimit ResetPasswordPerUser { get; set; } = new() { Permits = 30, Seconds = 60 * 60 };

    /// <summary>Assumption. All attempts to change the password: each costs hashes, and a change an event and an e-mail.</summary>
    public RateLimit ChangePasswordPerUser { get; set; } = new() { Permits = 30, Seconds = 60 * 60 };

    /// <summary>Assumption. Those with a wrong current password: against guessing from a stolen session.</summary>
    public RateLimit WrongPasswordPerUser { get; set; } = new() { Permits = 10, Seconds = 60 * 60 };

    public RateLimit UploadPerUser { get; set; } = new() { Permits = 60, Seconds = 60 * 60 };

    /// <summary>Assumption: requests, each for up to 50 files. Scrolling quickly through pictures takes a few per second.</summary>
    public RateLimit FileLinksPerUser { get; set; } = new() { Permits = 300, Seconds = 60 };

    /// <summary>Assumption: the web client confirms its subscription once whenever the app starts, in every tab.</summary>
    public RateLimit PushSubscriptionPerUser { get; set; } = new() { Permits = 120, Seconds = 10 * 60 };

    /// <summary>Assumption: far more than anybody mutes by hand. Every change is told to all devices of the person.</summary>
    public RateLimit ConversationSettingsPerUser { get; set; } = new() { Permits = 60, Seconds = 60 };

    public RateLimit For(RateLimitScope scope) => scope switch
    {
        RateLimitScope.SendPerUser => SendPerUser,
        RateLimitScope.SendPerConversation => SendPerConversation,
        RateLimitScope.CreateGroupPerUser => CreateGroupPerUser,
        RateLimitScope.SyncPerUser => SyncPerUser,
        RateLimitScope.SignInPerAccount => SignInPerAccount,
        RateLimitScope.SignInPerAccountDaily => SignInPerAccountDaily,
        RateLimitScope.SignInPerAccountFromAnywhere => SignInPerAccountFromAnywhere,
        RateLimitScope.SignInPerAddress => SignInPerAddress,
        RateLimitScope.RegisterPerAddress => RegisterPerAddress,
        RateLimitScope.CheckVerificationLinkPerAddress => CheckVerificationLinkPerAddress,
        RateLimitScope.CheckPasswordResetLinkPerAddress => CheckPasswordResetLinkPerAddress,
        RateLimitScope.VerificationEmailPerUser => VerificationEmailPerUser,
        RateLimitScope.CompleteRegistrationPerUser => CompleteRegistrationPerUser,
        RateLimitScope.RegistrationNoticePerUser => RegistrationNoticePerUser,
        RateLimitScope.ChangeUsernamePerUser => ChangeUsernamePerUser,
        RateLimitScope.UpdateProfilePerUser => UpdateProfilePerUser,
        RateLimitScope.RealtimeTicketPerSession => RealtimeTicketPerSession,
        RateLimitScope.ManageSessionsPerSession => ManageSessionsPerSession,
        RateLimitScope.LookupUserPerUser => LookupUserPerUser,
        RateLimitScope.CreateDirectPerUser => CreateDirectPerUser,
        RateLimitScope.CheckPeoplePerUser => CheckPeoplePerUser,
        RateLimitScope.ForgotPasswordPerAddress => ForgotPasswordPerAddress,
        RateLimitScope.PasswordResetEmailPerUser => PasswordResetEmailPerUser,
        RateLimitScope.ResetPasswordPerUser => ResetPasswordPerUser,
        RateLimitScope.ChangePasswordPerUser => ChangePasswordPerUser,
        RateLimitScope.WrongPasswordPerUser => WrongPasswordPerUser,
        RateLimitScope.UploadPerUser => UploadPerUser,
        RateLimitScope.FileLinksPerUser => FileLinksPerUser,
        RateLimitScope.PushSubscriptionPerUser => PushSubscriptionPerUser,
        RateLimitScope.ConversationSettingsPerUser => ConversationSettingsPerUser,
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };
}

internal sealed class RateLimitOptionsValidator : IValidateOptions<RateLimitOptions>
{
    public ValidateOptionsResult Validate(string? name, RateLimitOptions options)
    {
        var errors = Enum.GetValues<RateLimitScope>()
            .Where(scope => options.For(scope) is not { Permits: >= 1 and <= 1_000_000, Seconds: >= 1 and <= 86_400 })
            .Select(scope =>
                $"RateLimits__{scope}__Permits must be between 1 and 1000000, and __Seconds between 1 and 86400.")
            .ToArray();
        return errors.Length == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
