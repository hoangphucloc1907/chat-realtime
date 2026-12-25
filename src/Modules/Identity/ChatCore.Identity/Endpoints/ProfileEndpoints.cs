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

// Only the fields a client may set (SEC-002).
internal sealed record UpdateProfileRequest(
    JsonElement DisplayName,
    JsonElement AvatarAttachmentId,
    JsonElement Locale,
    JsonElement PresenceHidden,
    JsonElement PushPreviewEnabled)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record ChangeUsernameRequest(string? Username)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

/// <summary>Always the account of the access token: no path and no field names another one.</summary>
internal static class ProfileEndpoints
{
    private const string ProfileRoute = "/v1/me";
    private const string UsernameRoute = "/v1/me/username";

    public static void MapProfile(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ProfileRoute, ReadAsync).RequireAuthorization();
        endpoints.MapPatch(ProfileRoute, UpdateAsync).RequireAuthorization();
        endpoints.MapPut(UsernameRoute, ChangeUsernameAsync).RequireAuthorization();
    }

    private static async Task<IResult> ReadAsync(
        HttpContext http, ReadProfileHandler handler, CancellationToken cancellationToken) =>
        Answer(await handler.HandleAsync(Caller.From(http.User).UserId, cancellationToken));

    private static async Task<IResult> UpdateAsync(
        UpdateProfileRequest request,
        HttpContext http,
        UpdateProfileHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(ProfileRoute, request.UnknownFields?.Count ?? 0);
        return Answer(await handler.HandleAsync(
            new UpdateProfileCommand(
                Caller.From(http.User).UserId,
                request.DisplayName,
                request.AvatarAttachmentId,
                request.Locale,
                request.PresenceHidden,
                request.PushPreviewEnabled),
            cancellationToken));
    }

    private static async Task<IResult> ChangeUsernameAsync(
        ChangeUsernameRequest request,
        HttpContext http,
        ChangeUsernameHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(UsernameRoute, request.UnknownFields?.Count ?? 0);
        return Answer(await handler.HandleAsync(Caller.From(http.User).UserId, request.Username, cancellationToken));
    }

    private static IResult Answer(Result<AccountView> result) =>
        result.IsSuccess ? TypedResults.Ok(result.Value) : result.Failure.ToProblem();
}
