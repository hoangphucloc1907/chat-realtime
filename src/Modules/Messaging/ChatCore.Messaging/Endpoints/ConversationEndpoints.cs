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

// As above. Without both the request is refused, because it would do nothing.
internal sealed record AdvanceReceiptsRequest(long? DeliveredSeq, long? ReadSeq)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

// A merge patch: a field that is left out is not the same as null.
internal sealed record UpdateSettingsRequest(
    JsonElement MutedUntil, JsonElement MutedForSeconds, JsonElement Pinned, JsonElement Archived)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class ConversationEndpoints
{
    private const string SettingsRoute = "/v1/conversations/{conversation_id:guid}/me";
    private const string ReadRoute = "/v1/conversations/{conversation_id:guid}/read";
    private const string ReceiptsRoute = "/v1/conversations/{conversation_id:guid}/receipts";

    public static void MapConversations(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(OpenDirectHandler.Route, OpenDirectAsync);
        endpoints.MapPost(CreateGroupHandler.Route, CreateGroupAsync);
        endpoints.MapPost(ReadRoute, AdvanceReceiptsAsync);
        endpoints.MapGet(ReceiptsRoute, ReadReceiptsAsync);
        endpoints.MapPatch(SettingsRoute, UpdateSettingsAsync);
    }

    private static async Task<IResult> UpdateSettingsAsync(
        Guid conversation_id,
        UpdateSettingsRequest request,
        ClaimsPrincipal user,
        UpdateSettingsHandler handler,
        MessagingMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(SettingsRoute, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            new UpdateSettingsCommand(
                Caller.From(user),
                conversation_id,
                request.MutedUntil,
                request.MutedForSeconds,
                request.Pinned,
                request.Archived),
            cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }

    private static async Task<IResult> ReadReceiptsAsync(
        Guid conversation_id, ClaimsPrincipal user, ReadReceiptsHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(Caller.From(user), conversation_id, cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }

    private static async Task<IResult> AdvanceReceiptsAsync(
        Guid conversation_id,
        AdvanceReceiptsRequest request,
        ClaimsPrincipal user,
        AdvanceReceiptsHandler handler,
        MessagingMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(ReadRoute, request.UnknownFields?.Count ?? 0);
        var failure = await handler.HandleAsync(
            new AdvanceReceiptsCommand(Caller.From(user), conversation_id, request.DeliveredSeq, request.ReadSeq),
            cancellationToken);
        return failure is null ? TypedResults.StatusCode(StatusCodes.Status202Accepted) : failure.ToProblem();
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
