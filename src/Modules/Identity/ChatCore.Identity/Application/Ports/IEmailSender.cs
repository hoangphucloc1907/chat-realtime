namespace ChatCore.Identity.Application.Ports;

internal sealed record EmailMessage(string To, string Subject, string Text);

/// <summary>Port EmailSender. Returns when the mail server has accepted the message, and throws when it has not.</summary>
internal interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
