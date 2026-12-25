using ChatCore.Identity.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Identity.Endpoints;

internal static class RealtimeTicketEndpoint
{
    public static void MapRealtimeTickets(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/v1/realtime/tickets", IssueAsync).RequireAuthorization();

    private static async Task<IResult> IssueAsync(
        HttpContext http, IssueRealtimeTicketHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(Caller.From(http.User), cancellationToken);
        // No Location: a ticket cannot be read again.
        return result.IsSuccess ? TypedResults.Created((string?)null, result.Value) : result.Failure.ToProblem();
    }
}
