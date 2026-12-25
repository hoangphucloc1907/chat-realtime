using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;

namespace ChatCore.Identity.Application;

/// <summary>
/// The consumer identity-mailer (events-catalog §3): sends the e-mails about accounts. An event that comes again, after a
/// crash between sending and recording it, sends a second e-mail with a token of its own; both links work until one is
/// used.
/// </summary>
internal sealed class IdentityMailer(
    IAccountStore accounts,
    IEmailSender sender,
    AccountEmails emails,
    IRateLimiter limiter,
    IdentityMetrics metrics,
    TimeProvider time)
    : IEventConsumer<UserRegisteredV1>, IEventConsumer<UserVerificationRequestedV1>, IEventConsumer<UserRegistrationRepeatedV1>
{
    public const string Name = "identity-mailer";

    /// <summary>FR-002</summary>
    private static readonly TimeSpan _tokenLifetime = TimeSpan.FromHours(24);

    public Task HandleAsync(CloudEvent<UserRegisteredV1> received, CancellationToken cancellationToken) =>
        SendVerificationAsync(received.Data.UserId, cancellationToken);

    public Task HandleAsync(CloudEvent<UserVerificationRequestedV1> received, CancellationToken cancellationToken) =>
        SendVerificationAsync(received.Data.UserId, cancellationToken);

    public async Task HandleAsync(
        CloudEvent<UserRegistrationRepeatedV1> received, CancellationToken cancellationToken)
    {
        if (await accounts.FindRecipientAsync(received.Data.UserId, cancellationToken) is not { } recipient)
        {
            return;
        }

        // Anybody can cause this e-mail to anybody, so the mailbox is protected here and not by an answer of the api,
        // which would show that the account exists.
        var key = RateLimitKey.For(RateLimitScope.RegistrationNoticePerUser, received.Data.UserId);
        var decision = await limiter.AcquireAsync([key], cancellationToken);
        if (!decision.IsAllowed)
        {
            return;
        }

        try
        {
            await sender.SendAsync(AccountEmails.RegistrationRepeated(recipient), cancellationToken);
        }
        catch
        {
            await limiter.ReturnAsync(key, CancellationToken.None);
            throw;
        }

        metrics.CountEmail("registration_repeated");
    }

    private async Task SendVerificationAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (await accounts.FindRecipientAsync(userId, cancellationToken)
            is not { Status: UserStatus.Unverified } recipient)
        {
            return;
        }

        // Stored first: a link must work as soon as it is in the mailbox.
        var token = OneTimeToken.Create();
        await accounts.AddVerificationTokenAsync(
            new NewVerificationToken(
                UuidV7.Create(time), userId, OneTimeToken.Hash(token), time.GetUtcNow() + _tokenLifetime),
            cancellationToken);
        await sender.SendAsync(emails.Verification(recipient, token), cancellationToken);
        metrics.CountEmail("verification");
    }
}
