using System.Security.Claims;
using ChatCore.Identity.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Identity.Endpoints;

internal static class UserEndpoints
{
    public static void MapUsers(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/v1/users/lookup", LookupAsync).RequireAuthorization();

    private static async Task<IResult> LookupAsync(
        string? username, ClaimsPrincipal user, LookupUserHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(Caller.From(user), username, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Failure.ToProblem();
    }
}
