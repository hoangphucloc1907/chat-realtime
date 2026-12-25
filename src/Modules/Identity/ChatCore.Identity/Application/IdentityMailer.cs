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

    /// <summary>Nothing writes this event since STORY-0109; an instance of the previous release or the stream may still have one.</summary>
    public Task HandleAsync(CloudEvent<UserVerificationRequestedV1> received, CancellationToken cancellationToken) =>
        SendVerificationAsync(received.Data.UserId, cancellationToken);

    public async Task HandleAsync(
        CloudEvent<UserRegistrationRepeatedV1> received, CancellationToken cancellationToken)
    {
        if (await accounts.FindRecipientAsync(received.Data.UserId, cancellationToken) is not { } recipient)
        {
            return;
        }

        if (recipient.Status is UserStatus.Unverified)
        {
            // Entering the address again is how another link is requested (FR-002).
            await SendVerificationAsync(received.Data.UserId, recipient, cancellationToken);
            return;
        }

        await SendLimitedAsync(
            RateLimitKey.For(RateLimitScope.RegistrationNoticePerUser, received.Data.UserId),
            "registration_repeated",
            () => Task.FromResult(AccountEmails.RegistrationRepeated(recipient)),
            cancellationToken);
    }

    private async Task SendVerificationAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (await accounts.FindRecipientAsync(userId, cancellationToken) is { Status: UserStatus.Unverified } recipient)
        {
            await SendVerificationAsync(userId, recipient, cancellationToken);
        }
    }

    private Task SendVerificationAsync(Guid userId, EmailRecipient recipient, CancellationToken cancellationToken) =>
        SendLimitedAsync(
            RateLimitKey.For(RateLimitScope.VerificationEmailPerUser, userId),
            "verification",
            async () =>
            {
                // Stored first: a link must work as soon as it is in the mailbox.
                var token = OneTimeToken.Create();
                await accounts.AddVerificationTokenAsync(
                    new NewVerificationToken(
                        UuidV7.Create(time), userId, OneTimeToken.Hash(token), time.GetUtcNow() + _tokenLifetime),
                    cancellationToken);
                return emails.Verification(recipient, token);
            },
            cancellationToken);

    /// <summary>
    /// Anybody can cause these e-mails to anybody, so the mailbox is protected here and not by an answer of the api, which
    /// would show that the account exists. Beyond the limit nothing is sent.
    /// </summary>
    private async Task SendLimitedAsync(
        RateLimitKey key, string kind, Func<Task<EmailMessage>> compose, CancellationToken cancellationToken)
    {
        var decision = await limiter.AcquireAsync([key], cancellationToken);
        if (!decision.IsAllowed)
        {
            return;
        }

        try
        {
            await sender.SendAsync(await compose(), cancellationToken);
        }
        catch
        {
            await limiter.ReturnAsync(key, CancellationToken.None);
            throw;
        }

        metrics.CountEmail(kind);
    }
}
