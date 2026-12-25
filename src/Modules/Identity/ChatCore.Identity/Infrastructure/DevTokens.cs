using System.Diagnostics.CodeAnalysis;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// Sign-in without an account, for tests and development, next to the real one (<see cref="BearerAuthenticationHandler"/>),
/// and a WebSocket without a ticket, next to the real ones (<see cref="ValkeyRealtimeTickets"/>). The token
/// <c>dev.{user_id}.{device_id}</c> is accepted as it is, without any proof, so the process refuses to start with it
/// outside the Development environment.
/// </summary>
internal sealed class DevTokenOptions
{
    public const string Section = "Auth";

    public bool DevTokens { get; set; }
}

internal sealed class DevTokenOptionsValidator(IHostEnvironment environment) : IValidateOptions<DevTokenOptions>
{
    public ValidateOptionsResult Validate(string? name, DevTokenOptions options) =>
        options.DevTokens && !environment.IsDevelopment()
            ? ValidateOptionsResult.Fail("Auth__DevTokens lets anyone act as any user; it is allowed only in Development.")
            : ValidateOptionsResult.Success;
}

internal static class DevToken
{
    public static bool TryParse(string token, [NotNullWhen(true)] out Caller? caller)
    {
        var parts = token.Split('.');
        if (parts is ["dev", var user, var device]
            && Guid.TryParse(user, out var userId)
            && Guid.TryParse(device, out var deviceId))
        {
            // One session per device is enough for development.
            caller = new Caller(userId, SessionId: deviceId, deviceId, DefaultWorkspace.Id);
            return true;
        }

        caller = null;
        return false;
    }

    /// <summary>Real sessions and devices get different IDs.</summary>
    public static bool IsFrom(Caller caller) => caller.SessionId == caller.DeviceId;
}
