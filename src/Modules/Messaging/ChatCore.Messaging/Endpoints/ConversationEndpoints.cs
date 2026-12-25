using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Messaging.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Messaging.Endpoints;

// Only the fields a client may set (SEC-002), all optional so that a missing one is reported by name.
internal sealed record CreateGroupRequest(string? Title, IReadOnlyList<Guid>? MemberIds)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

// As above: a missing field is reported by name.
internal sealed record OpenDirectRequest(Guid? UserId)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class ConversationEndpoints
{
    public static void MapConversations(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(OpenDirectHandler.Route, OpenDirectAsync);
        endpoints.MapPost(CreateGroupHandler.Route, CreateGroupAsync);
    }

    private static async Task<IResult> OpenDirectAsync(
        OpenDirectRequest request,
        ClaimsPrincipal user,
        OpenDirectHandler handler,
        MessagingMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(OpenDirectHandler.Route, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            new OpenDirectCommand(Caller.From(user), request.UserId), cancellationToken);
        return result.IsSuccess
            ? TypedResults.Json(
                result.Value.Conversation,
                statusCode: result.Value.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : result.Failure.ToProblem();
    }

    private static async Task<IResult> CreateGroupAsync(
        CreateGroupRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        ClaimsPrincipal user,
        CreateGroupHandler handler,
        MessagingMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(CreateGroupHandler.Route, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            new CreateGroupCommand(Caller.From(user), request.Title, request.MemberIds, idempotencyKey),
            cancellationToken);
        return result.IsSuccess
            ? TypedResults.Json(result.Value.Body, statusCode: result.Value.StatusCode)
            : result.Failure.ToProblem();
    }
}
