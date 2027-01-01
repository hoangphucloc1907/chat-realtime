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
    private const string PublicKey = "vapid_public_key";

    public static VapidPublicKey? FindPublicKey(ISecretSource secrets) => VapidPublicKey.Parse(secrets.Find(PublicKey));

    public ValidateOptionsResult Validate(string? name, PushOptions options) =>
        FindPublicKey(secrets) is null
            ? ValidateOptionsResult.Fail(
                $"The secret {PublicKey} is missing or is no P-256 public key in base64url (node scripts/dev-secrets.mjs makes one).")
            : ValidateOptionsResult.Success;
}
