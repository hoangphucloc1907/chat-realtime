using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Messaging.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Messaging.Endpoints;

// Only the fields a client may set (SEC-002). Everything is optional here, so that a missing field is reported by name.
internal sealed record SendMessageRequest(
    Guid? ClientMsgId, string? Type, JsonElement? Content, JsonElement? Metadata, long? ReplyToSeq)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class MessageEndpoints
{
    private const string Route = "/v1/conversations/{conversation_id:guid}/messages";
    private const string ChangesRoute = "/v1/conversations/{conversation_id:guid}/changes";
    private const string ReceiptsRoute = Route + "/{message_id:guid}/receipts";

    public static void MapMessages(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Route, SendAsync);
        endpoints.MapGet(Route, ReadHistoryAsync);
        endpoints.MapGet(ChangesRoute, ListChangesAsync);
        endpoints.MapGet(ReceiptsRoute, ReadReceiptsAsync);
    }

    private static async Task<IResult> ReadReceiptsAsync(
        Guid conversation_id,
        Guid message_id,
        ClaimsPrincipal user,
        ReadMessageReceiptsHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(Caller.From(user), conversation_id, message_id, cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }

    private static async Task<IResult> SendAsync(
        Guid conversation_id,
        SendMessageRequest request,
        ClaimsPrincipal user,
        SendMessageHandler handler,
        MessagingMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(Route, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            new SendMessageCommand(
                Caller.From(user),
                conversation_id,
                request.ClientMsgId,
                request.Type,
                request.Content,
                request.Metadata,
                request.ReplyToSeq),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return result.Failure.ToProblem();
        }

        return TypedResults.Json(
            result.Value.Message,
            statusCode: result.Value.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK);
    }

    private static async Task<IResult> ReadHistoryAsync(
        Guid conversation_id,
        long? after_seq,
        long? before_seq,
        long? around_seq,
        int? limit,
        ClaimsPrincipal user,
        ReadHistoryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new ReadHistoryQuery(Caller.From(user), conversation_id, after_seq, before_seq, around_seq, limit),
            cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }

    private static async Task<IResult> ListChangesAsync(
        Guid conversation_id,
        long? after_mod_seq,
        int? limit,
        ClaimsPrincipal user,
        ListChangesHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new ListChangesQuery(Caller.From(user), conversation_id, after_mod_seq, limit), cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }
}
