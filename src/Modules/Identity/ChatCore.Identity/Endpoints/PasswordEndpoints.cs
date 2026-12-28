using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Identity.Application;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Identity.Endpoints;

// Only the fields a client may set (SEC-002). Everything is optional here, so that a missing field is reported by name.
internal sealed record ForgotPasswordRequest(string? Email)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record ResetPasswordRequest(string? Token, string? NewPassword, SignInDevice? Device)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record CheckPasswordResetLinkRequest(string? Token)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword, bool? RevokeOtherSessions)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class PasswordEndpoints
{
    private const string ForgotRoute = "/v1/auth/password/forgot";
    private const string ResetRoute = "/v1/auth/password/reset";
    private const string CheckRoute = "/v1/auth/password/reset/check";
    private const string ChangeRoute = "/v1/auth/password/change";

    public static void MapPasswords(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(ForgotRoute, ForgotAsync).AllowAnonymous();
        endpoints.MapPost(ResetRoute, ResetAsync).AllowAnonymous();
        endpoints.MapPost(CheckRoute, CheckAsync).AllowAnonymous();
        // Always the account of the access token: no field names another one.
        endpoints.MapPost(ChangeRoute, ChangeAsync).RequireAuthorization();
    }

    private static async Task<IResult> ForgotAsync(
        ForgotPasswordRequest request,
        HttpContext http,
        ForgotPasswordHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(ForgotRoute, request.UnknownFields?.Count ?? 0);
        var failure = await handler.HandleAsync(request.Email, http.Connection.RemoteIpAddress, cancellationToken);
        return failure is null ? TypedResults.StatusCode(StatusCodes.Status202Accepted) : failure.ToProblem();
    }

    private static async Task<IResult> ResetAsync(
        ResetPasswordRequest request,
        HttpContext http,
        ResetPasswordHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(
            ResetRoute, (request.UnknownFields?.Count ?? 0) + (request.Device?.UnknownFields?.Count ?? 0));
        var result = await handler.HandleAsync(
            new ResetPasswordCommand(
                request.Token,
                request.NewPassword,
                request.Device is not null,
                request.Device?.Id,
                request.Device?.Name,
                RequestOrigin.Of(http)),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return result.Failure.ToProblem();
        }

        return result.Value.DeviceId is null ? TypedResults.NoContent() : TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> CheckAsync(
        CheckPasswordResetLinkRequest request,
        HttpContext http,
        CheckPasswordResetLinkHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(CheckRoute, request.UnknownFields?.Count ?? 0);
        var failure = await handler.HandleAsync(request.Token, http.Connection.RemoteIpAddress, cancellationToken);
        return failure is null ? TypedResults.NoContent() : failure.ToProblem();
    }

    private static async Task<IResult> ChangeAsync(
        ChangePasswordRequest request,
        HttpContext http,
        ChangePasswordHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(ChangeRoute, request.UnknownFields?.Count ?? 0);
        var caller = Caller.From(http.User);
        var failure = await handler.HandleAsync(
            new ChangePasswordCommand(
                caller.UserId,
                caller.SessionId,
                request.CurrentPassword,
                request.NewPassword,
                request.RevokeOtherSessions ?? true,
                RequestOrigin.Of(http)),
            cancellationToken);
        return failure is null ? TypedResults.NoContent() : failure.ToProblem();
    }
}
