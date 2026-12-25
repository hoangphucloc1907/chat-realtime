using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Identity.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Identity.Endpoints;

// Only the fields a client may set (SEC-002). Everything is optional here, so that a missing field is reported by name.
internal sealed record RegisterRequest(string? Email, string? Password, string? DisplayName, string? Locale)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record VerifyEmailRequest(string? Token)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class AccountEndpoints
{
    private const string RegisterRoute = "/v1/auth/register";
    private const string VerifyRoute = "/v1/auth/verify-email";

    public static void MapAccounts(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(RegisterRoute, RegisterAsync).AllowAnonymous();
        endpoints.MapPost(VerifyRoute, VerifyAsync).AllowAnonymous();
        endpoints.MapPost(VerifyRoute + "/resend", ResendAsync);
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
            new RegisterCommand(
                request.Email, request.Password, request.DisplayName, request.Locale, http.Connection.RemoteIpAddress),
            cancellationToken);
        return ToResult(failure, StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> VerifyAsync(
        VerifyEmailRequest request, VerifyEmailHandler handler, IdentityMetrics metrics, CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(VerifyRoute, request.UnknownFields?.Count ?? 0);
        return ToResult(await handler.VerifyAsync(request.Token, cancellationToken), StatusCodes.Status204NoContent);
    }

    private static async Task<IResult> ResendAsync(
        ClaimsPrincipal user, VerifyEmailHandler handler, CancellationToken cancellationToken) =>
        ToResult(await handler.ResendAsync(Caller.From(user), cancellationToken), StatusCodes.Status202Accepted);

    private static IResult ToResult(Failure? failure, int success) =>
        failure is null ? TypedResults.StatusCode(success) : failure.ToProblem();
}
