using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Identity.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Identity.Endpoints;

// Only the fields a client may set (SEC-002). Everything is optional here, so that a missing field is reported by name.
internal sealed record RegisterRequest(string? Email, string? Locale)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record VerifyEmailRequest(string? Token, string? Password, string? DisplayName, string? Username)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record CheckVerificationLinkRequest(string? Token)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class AccountEndpoints
{
    private const string RegisterRoute = "/v1/auth/register";
    private const string VerifyRoute = "/v1/auth/verify-email";
    private const string CheckRoute = "/v1/auth/verify-email/check";

    public static void MapAccounts(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(RegisterRoute, RegisterAsync).AllowAnonymous();
        endpoints.MapPost(VerifyRoute, VerifyAsync).AllowAnonymous();
        endpoints.MapPost(CheckRoute, CheckAsync).AllowAnonymous();
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        HttpContext http,
        RegisterHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(RegisterRoute, request.UnknownFields?.Count ?? 0);
        var failure = await handler.HandleAsync(
            new RegisterCommand(request.Email, request.Locale, http.Connection.RemoteIpAddress), cancellationToken);
        return ToResult(failure, StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> VerifyAsync(
        VerifyEmailRequest request, VerifyEmailHandler handler, IdentityMetrics metrics, CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(VerifyRoute, request.UnknownFields?.Count ?? 0);
        var failure = await handler.HandleAsync(
            new VerifyEmailCommand(request.Token, request.Password, request.DisplayName, request.Username), cancellationToken);
        return ToResult(failure, StatusCodes.Status204NoContent);
    }

    private static async Task<IResult> CheckAsync(
        CheckVerificationLinkRequest request,
        HttpContext http,
        CheckVerificationLinkHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(CheckRoute, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(request.Token, http.Connection.RemoteIpAddress, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Failure.ToProblem();
    }

    private static IResult ToResult(Failure? failure, int success) =>
        failure is null ? TypedResults.StatusCode(success) : failure.ToProblem();
}
