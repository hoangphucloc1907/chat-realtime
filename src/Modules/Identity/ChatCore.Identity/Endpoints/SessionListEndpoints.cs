using ChatCore.Identity.Application;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Identity.Endpoints;

/// <summary>Always the account of the access token: a session of somebody else does not exist here.</summary>
internal static class SessionListEndpoints
{
    private const string Route = "/v1/me/sessions";

    public static void MapSessionList(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, ListAsync).RequireAuthorization();
        endpoints.MapDelete(Route + "/{session_id:guid}", EndAsync).RequireAuthorization();
        endpoints.MapPost(Route + "/revoke-others", EndOthersAsync).RequireAuthorization();
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, ListSessionsHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(Caller.From(http.User), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Failure.ToProblem();
    }

    private static async Task<IResult> EndAsync(Guid session_id, HttpContext http, RemoteSignOutHandler handler) =>
        Answer(await handler.EndAsync(Caller.From(http.User), session_id, RequestOrigin.Of(http)));

    private static async Task<IResult> EndOthersAsync(HttpContext http, RemoteSignOutHandler handler) =>
        Answer(await handler.EndOthersAsync(Caller.From(http.User), RequestOrigin.Of(http)));

    private static IResult Answer(Failure? failure) =>
        failure is null ? TypedResults.NoContent() : failure.ToProblem();
}
