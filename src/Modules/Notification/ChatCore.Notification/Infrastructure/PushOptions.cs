using System.Net.Mail;
using ChatCore.Notification.Domain;
using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Notification.Infrastructure;

internal sealed class PushOptions
{
    public const string Section = "Push";

    /// <summary>Chrome, Firefox, Safari, Edge, in this order.</summary>
    public string AllowedHosts { get; set; } =
        "fcm.googleapis.com, updates.push.services.mozilla.com, *.push.apple.com, *.notify.windows.com";

    /// <summary>Whom a push service can turn to. Every one of them sees it (RFC 8292), so there is no default.</summary>
    public string VapidSubject { get; set; } = "";

    /// <summary>At most one push in this time for each person and conversation (BR-020, INV-41); longer in a storm (RB-09).</summary>
    public int CoalesceSeconds { get; set; } = 10;
}

internal sealed class PushOptionsValidator : IValidateOptions<PushOptions>
{
    public ValidateOptionsResult Validate(string? name, PushOptions options) =>
        PushHosts.Parse(options.AllowedHosts) is null
            ? ValidateOptionsResult.Fail(
                "Push__AllowedHosts must be names of hosts separated by commas; *.example.com stands for those below it.")
            : ValidateOptionsResult.Success;
}

/// <summary>Stops the process at startup when browsers could not use the key (CG-07).</summary>
internal sealed class VapidPublicKeyValidator(ISecretSource secrets) : IValidateOptions<PushOptions>
{
    public const string PublicKey = "vapid_public_key";

    public static VapidPublicKey? FindPublicKey(ISecretSource secrets) => VapidPublicKey.Parse(secrets.Find(PublicKey));

    public ValidateOptionsResult Validate(string? name, PushOptions options) =>
        FindPublicKey(secrets) is null
            ? ValidateOptionsResult.Fail(
                $"The secret {PublicKey} is missing or is no P-256 public key in base64url (node scripts/dev-secrets.mjs makes one).")
            : ValidateOptionsResult.Success;
}

/// <summary>What only the role needs that sends. A wrong key would otherwise show only as 401 or 403 of every push.</summary>
internal sealed class PushSenderValidator(ISecretSource secrets) : IValidateOptions<PushOptions>
{
    private const string PrivateKey = "vapid_private_key";

    public static VapidKeyPair? FindKeys(ISecretSource secrets) =>
        VapidKeyPair.Parse(secrets.Find(VapidPublicKeyValidator.PublicKey), secrets.Find(PrivateKey));

    public ValidateOptionsResult Validate(string? name, PushOptions options)
    {
        var errors = new List<string>();
        if (!IsContact(options.VapidSubject))
        {
            errors.Add("Push__VapidSubject must be a contact address: mailto: with an e-mail address, or an https URL.");
        }

        if (options.CoalesceSeconds is < 1 or > 300)
        {
            errors.Add("Push__CoalesceSeconds must be between 1 and 300.");
        }

        if (FindKeys(secrets) is null)
        {
            errors.Add(
                $"The secrets {PrivateKey} and {VapidPublicKeyValidator.PublicKey} must be a P-256 key pair in base64url (node scripts/dev-secrets.mjs makes one).");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    // The library writes it into JSON as it is.
    private static bool IsContact(string subject) =>
        !subject.AsSpan().ContainsAny('"', '\\')
        && Uri.TryCreate(subject, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps
            || (subject.StartsWith("mailto:", StringComparison.Ordinal) && MailAddress.TryCreate(subject["mailto:".Length..], out _)));
}
