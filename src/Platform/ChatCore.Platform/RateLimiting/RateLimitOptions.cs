using Microsoft.Extensions.Options;

namespace ChatCore.Platform.RateLimiting;

internal sealed class RateLimit
{
    public int Permits { get; set; }

    public int Seconds { get; set; }
}

/// <summary>RateLimits__{scope}__Permits and __Seconds; the defaults are the values of BR-025, and an assumption for sync.</summary>
internal sealed class RateLimitOptions
{
    public const string Section = "RateLimits";

    public RateLimit SendPerUser { get; set; } = new() { Permits = 20, Seconds = 10 };

    public RateLimit SendPerConversation { get; set; } = new() { Permits = 60, Seconds = 10 };

    public RateLimit CreateGroupPerUser { get; set; } = new() { Permits = 10, Seconds = 60 * 60 };

    /// <summary>All devices of a user together; a full sync of 1,000 conversations takes 20 pages.</summary>
    public RateLimit SyncPerUser { get; set; } = new() { Permits = 60, Seconds = 10 };

    public RateLimit SignInPerAccount { get; set; } = new() { Permits = 10, Seconds = 15 * 60 };

    public RateLimit SignInPerAddress { get; set; } = new() { Permits = 50, Seconds = 15 * 60 };

    public RateLimit For(RateLimitScope scope) => scope switch
    {
        RateLimitScope.SendPerUser => SendPerUser,
        RateLimitScope.SendPerConversation => SendPerConversation,
        RateLimitScope.CreateGroupPerUser => CreateGroupPerUser,
        RateLimitScope.SyncPerUser => SyncPerUser,
        RateLimitScope.SignInPerAccount => SignInPerAccount,
        RateLimitScope.SignInPerAddress => SignInPerAddress,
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
