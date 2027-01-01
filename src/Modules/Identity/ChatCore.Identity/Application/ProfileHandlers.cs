using System.Text.Json;
using ChatCore.Identity.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Platform.Features;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>
/// A JSON Merge Patch (RFC 7396) as the client sent it, not validated yet: a field that is left out is Undefined and stays
/// as it is, which is not the same as null.
/// </summary>
internal sealed record UpdateProfileCommand(
    Guid UserId,
    JsonElement DisplayName,
    JsonElement AvatarAttachmentId,
    JsonElement Locale,
    JsonElement PresenceHidden,
    JsonElement PushPreviewEnabled);

internal sealed class ReadProfileHandler(IProfileStore profiles)
{
    /// <summary>
    /// The access token can be a little older than the end of the account. For the client that is the same as a session that
    /// has ended.
    /// </summary>
    public static Failure NoAccount { get; } = new(FailureKind.Unauthenticated, "unauthorized");

    public async Task<Result<AccountView>> HandleAsync(Guid userId, CancellationToken cancellationToken) =>
        await profiles.FindAsync(userId, cancellationToken) is { } account ? AccountView.From(account) : NoAccount;
}

/// <summary>Changes the caller's own profile and settings (FR-006); all fields or none.</summary>
internal sealed class UpdateProfileHandler(
    IFeatureFlags flags, IRateLimiter limiter, IProfileStore profiles, IAttachmentQuery attachments, IdentityMetrics metrics)
{
    /// <summary>Also for the username. The profile can be read without it.</summary>
    public const string Flag = "accounts.profile";
    private const string AvatarField = "/avatar_attachment_id";

    public async Task<Result<AccountView>> HandleAsync(UpdateProfileCommand command, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        var change = Read(command);
        if (!change.IsSuccess)
        {
            metrics.CountProfileUpdate("invalid");
            return change.Failure;
        }

        // Every change is an event, and the outbox is shared with the messages.
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.UpdateProfilePerUser, command.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            metrics.CountProfileUpdate("rate_limited");
            return Failure.RateLimited(decision.RetryAfter);
        }

        if (change.Value.Avatar?.AttachmentId is { } picture
            && await CheckPictureAsync(picture, command.UserId, cancellationToken) is { } refused)
        {
            metrics.CountProfileUpdate("invalid");
            return refused;
        }

        if (await profiles.UpdateAsync(command.UserId, change.Value, cancellationToken) is not { } account)
        {
            return ReadProfileHandler.NoAccount;
        }

        metrics.CountProfileUpdate("accepted");
        return AccountView.From(account);
    }

    /// <summary>Somebody else's file gets the same answer as one that does not exist.</summary>
    private async Task<Failure?> CheckPictureAsync(Guid picture, Guid owner, CancellationToken cancellationToken) =>
        await attachments.FindAvatarAsync(picture, owner, cancellationToken) switch
        {
            AvatarState.Ready => null,
            AvatarState.NotReady => Failure.Invalid(AvatarField, "not_ready", "The picture is still being processed."),
            AvatarState.Rejected => Failure.Invalid(AvatarField, "rejected", "The picture could not be read or is too large."),
            _ => Failure.Invalid(AvatarField, "not_found", "There is no such picture."),
        };

    private static Result<ProfileChange> Read(UpdateProfileCommand command)
    {
        string? displayName = null;
        if (IsSent(command.DisplayName))
        {
            var text = ReadText("/display_name", command.DisplayName);
            var name = text.IsSuccess ? ProfileRules.ReadDisplayName(text.Value) : text;
            if (!name.IsSuccess)
            {
                return name.Failure;
            }

            displayName = name.Value;
        }

        AvatarChange? avatar = null;
        switch (command.AvatarAttachmentId.ValueKind)
        {
            case JsonValueKind.Undefined:
                break;
            case JsonValueKind.Null:
                avatar = new AvatarChange(null);
                break;
            case JsonValueKind.String when command.AvatarAttachmentId.TryGetGuid(out var picture):
                avatar = new AvatarChange(picture);
                break;
            default:
                return Failure.Invalid(AvatarField, "invalid_format", "The value must be the ID of an attachment.");
        }

        string? locale = null;
        if (IsSent(command.Locale))
        {
            var text = ReadText("/locale", command.Locale);
            if ((text.Failure ?? ProfileRules.CheckLocale(text.Value)) is { } invalid)
            {
                return invalid;
            }

            locale = text.Value;
        }

        if ((CheckSwitch("/presence_hidden", command.PresenceHidden)
            ?? CheckSwitch("/push_preview_enabled", command.PushPreviewEnabled)) is { } wrong)
        {
            return wrong;
        }

        return new ProfileChange(
            displayName,
            avatar,
            locale,
            IsSent(command.PresenceHidden) ? command.PresenceHidden.GetBoolean() : null,
            IsSent(command.PushPreviewEnabled) ? command.PushPreviewEnabled.GetBoolean() : null);
    }

    private static bool IsSent(JsonElement value) => value.ValueKind is not JsonValueKind.Undefined;

    private static Result<string> ReadText(string field, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return Failure.Required(field);
            case JsonValueKind.String:
                try
                {
                    return value.GetString()!;
                }
                catch (InvalidOperationException)
                {
                    // Half of a surrogate pair, which JSON can express.
                    return Failure.Invalid(field, "invalid_format", "The text contains something that is not a character.");
                }

            default:
                return Failure.Invalid(field, "invalid_format", "The value must be a string.");
        }
    }

    private static Failure? CheckSwitch(string field, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False => null,
        JsonValueKind.Null => Failure.Required(field),
        _ => Failure.Invalid(field, "invalid_format", "The value must be true or false."),
    };
}

/// <summary>Sets or changes the caller's own username (BR-001).</summary>
internal sealed class ChangeUsernameHandler(
    IFeatureFlags flags, IRateLimiter limiter, IProfileStore profiles, IdentityMetrics metrics)
{
    public async Task<Result<AccountView>> HandleAsync(
        Guid userId, string? username, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(UpdateProfileHandler.Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        if (ProfileRules.CheckUsername(username) is { } invalid)
        {
            return Fail("invalid", invalid);
        }

        // The answer tells whether a username is taken, so nobody may ask as often as they like.
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.ChangeUsernamePerUser, userId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Fail("rate_limited", Failure.RateLimited(decision.RetryAfter));
        }

        var outcome = await profiles.ChangeUsernameAsync(userId, username!, cancellationToken);
        switch (outcome.Result)
        {
            case UsernameChange.Changed or UsernameChange.Unchanged:
                metrics.CountUsernameChange(outcome.Result is UsernameChange.Changed ? "changed" : "unchanged");
                return AccountView.From(outcome.Account!);
            case UsernameChange.Taken:
                return Fail("taken", ProfileRules.UsernameTaken);
            case UsernameChange.TooEarly:
                return Fail("too_early", new Failure(
                    FailureKind.RuleViolation,
                    "username.changed_recently",
                    $"The username can be changed once in {Domain.Username.ChangeInterval.Days} days.")
                {
                    RetryAfter = outcome.Wait,
                });
            default:
                return ReadProfileHandler.NoAccount;
        }
    }

    private Failure Fail(string result, Failure failure)
    {
        metrics.CountUsernameChange(result);
        return failure;
    }
}
