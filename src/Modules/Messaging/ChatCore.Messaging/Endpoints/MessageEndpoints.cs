using System.Security.Claims;
using ChatCore.Messaging.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Messaging.Endpoints;

// Only the fields a client may set (SEC-002). Everything is optional here, so that a missing field is reported by name.
internal sealed record SendMessageRequest(Guid? ClientMsgId, string? Type, IReadOnlyList<ContentBlockInput?>? Content);

internal static class MessageEndpoints
{
    public static void MapMessages(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/v1/conversations/{conversation_id:guid}/messages", SendAsync);

    private static async Task<IResult> SendAsync(
        Guid conversation_id,
        SendMessageRequest request,
        ClaimsPrincipal user,
        SendMessageHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new SendMessageCommand(
                Caller.From(user), conversation_id, request.ClientMsgId, request.Type, request.Content),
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
