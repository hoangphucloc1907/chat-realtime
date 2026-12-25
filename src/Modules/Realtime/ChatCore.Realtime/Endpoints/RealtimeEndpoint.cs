using ChatCore.Realtime.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Realtime.Endpoints;

internal static class RealtimeEndpoint
{
    private const string Subprotocol = "chatcore.v1";

    // The ticket is the authentication, so the endpoint itself is open to everyone.
    public static void MapRealtime(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/rt/v1", AcceptAsync).AllowAnonymous();

    private static async Task<IResult> AcceptAsync(
        HttpContext context, ConnectionHandler handler, CancellationToken cancellationToken)
    {
        if (!context.WebSockets.IsWebSocketRequest
            || !context.WebSockets.WebSocketRequestedProtocols.Contains(Subprotocol))
        {
            return TypedResults.StatusCode(StatusCodes.Status400BadRequest);
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync(Subprotocol);
        await handler.RunAsync(socket, context.Request.Query["ticket"].ToString(), cancellationToken);
        return TypedResults.Empty;
    }
}
