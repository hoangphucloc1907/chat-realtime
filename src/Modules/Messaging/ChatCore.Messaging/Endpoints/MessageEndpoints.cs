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

    public static void MapMessages(this IEndpointRouteBuilder endpoints) => endpoints.MapPost(Route, SendAsync);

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
}
