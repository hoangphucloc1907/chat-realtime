using System.Security.Claims;
using ChatCore.Messaging.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Messaging.Endpoints;

internal static class InboxEndpoints
{
    public static void MapInbox(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/v1/sync/inbox", ReadAsync);

    private static async Task<IResult> ReadAsync(
        string? cursor,
        int? limit,
        string? filter,
        ClaimsPrincipal user,
        ReadInboxHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new ReadInboxQuery(Caller.From(user), cursor, limit, filter), cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }
}
