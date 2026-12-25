using System.Diagnostics;
using ChatCore.Identity.Application.Ports;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Utils;

namespace ChatCore.Identity.Infrastructure;

internal enum SmtpSecurity
{
    /// <summary>Only for a server that is reached without leaving the machine or the Compose network, such as Mailpit.</summary>
    None,
    StartTls,
    Tls,
}

internal sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>Selects the adapter; so far there is only one.</summary>
    public string Provider { get; set; } = "smtp";

    public string SmtpHost { get; set; } = "";

    public int SmtpPort { get; set; } = 587;

    public SmtpSecurity SmtpSecurity { get; set; } = SmtpSecurity.StartTls;

    public string From { get; set; } = "";
}

internal sealed class EmailOptionsValidator : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options)
    {
        var errors = new List<string>();
        if (options.Provider != "smtp")
        {
            errors.Add("Email__Provider must be smtp.");
        }

        if (string.IsNullOrWhiteSpace(options.SmtpHost))
        {
            errors.Add("Email__SmtpHost is required.");
        }

        if (options.SmtpPort is < 1 or > 65_535)
        {
            errors.Add("Email__SmtpPort must be between 1 and 65535.");
        }

        if (!MailboxAddress.TryParse(options.From, out _))
        {
            errors.Add("Email__From must be an e-mail address, with or without a name.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

internal sealed class SmtpEmailSender(EmailOptions options) : IEmailSender
{
    /// <summary>Flow F15.</summary>
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

    private static readonly ActivitySource _activities = new("ChatCore.Identity.Email");

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        using var activity = _activities.StartActivity("send email", ActivityKind.Client);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        using var mail = Compose(message);
        using var client = new SmtpClient();
        await client.ConnectAsync(
            options.SmtpHost,
            options.SmtpPort,
            options.SmtpSecurity switch
            {
                SmtpSecurity.None => SecureSocketOptions.None,
                SmtpSecurity.Tls => SecureSocketOptions.SslOnConnect,
                _ => SecureSocketOptions.StartTls,
            },
            deadline.Token);
        await client.SendAsync(mail, deadline.Token);
        try
        {
            await client.DisconnectAsync(quit: true, deadline.Token);
        }
        catch (Exception exception) when (
            exception is IOException or ProtocolException or ServiceNotConnectedException or OperationCanceledException)
        {
            // The server has accepted the message; failing now would send it a second time.
        }
    }

    private MimeMessage Compose(EmailMessage message)
    {
        var from = MailboxAddress.Parse(options.From);
        var mail = new MimeMessage
        {
            Subject = message.Subject,
            Body = new TextPart("plain") { Text = message.Text },
            // The default contains the name of this machine.
            MessageId = MimeUtils.GenerateMessageId(from.Domain),
        };
        mail.From.Add(from);
        mail.To.Add(new MailboxAddress(null, message.To));
        // No automatic replies such as "out of office" (RFC 3834).
        mail.Headers.Add(HeaderId.AutoSubmitted, "auto-generated");
        return mail;
    }
}
