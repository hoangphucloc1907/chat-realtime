using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Identity.Application;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.Identity.Endpoints;

// Only the fields a client may set (SEC-002). Everything is optional here, so that a missing field is reported by name.
internal sealed record SignInDevice(Guid? Id, string? Name)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record SignInRequest(string? Email, string? Password, SignInDevice? Device)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class SessionEndpoints
{
    public const string RefreshCookie = "__Secure-chatcore_refresh";
    private const string SignInRoute = "/v1/auth/login";

    public static void MapSessions(this IEndpointRouteBuilder endpoints)
    {
        // No check of Origin: the request has no cookie that counts, and a form of another site cannot send JSON.
        endpoints.MapPost(SignInRoute, SignInAsync).AllowAnonymous();
        // The cookie is the only proof here, so other sites are kept out twice: SameSite=Strict and Origin (SEC-011).
        endpoints.MapPost("/v1/auth/refresh", RefreshAsync).AllowAnonymous().AddEndpointFilter(RequireOwnOriginAsync);
        endpoints.MapPost("/v1/auth/logout", SignOutAsync).AllowAnonymous().AddEndpointFilter(RequireOwnOriginAsync);
        // Traefik publishes only /v1 and /rt/v1, so this is for the servers of the internal network (ADR-0013 §8).
        endpoints.MapGet("/.well-known/jwks.json", (PublicKeysHandler handler) => TypedResults.Ok(handler.Handle()))
            .AllowAnonymous();
    }

    private static async Task<IResult> SignInAsync(
        SignInRequest request,
        HttpContext http,
        SignInHandler handler,
        IdentityMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(
            SignInRoute, (request.UnknownFields?.Count ?? 0) + (request.Device?.UnknownFields?.Count ?? 0));
        return Answer(http, await handler.HandleAsync(
            new SignInCommand(
                request.Email,
                request.Password,
                request.Device is not null,
                request.Device?.Id,
                request.Device?.Name,
                RequestOrigin.Of(http)),
            cancellationToken));
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext http, RefreshHandler handler, CancellationToken cancellationToken) =>
        // The cookie stays when the answer is 401. The answer may be late, and the browser may have signed in again since.
        Answer(http, await handler.HandleAsync(
            http.Request.Cookies[RefreshCookie], RequestOrigin.Of(http), cancellationToken));

    private static async Task<IResult> SignOutAsync(
        HttpContext http, SignOutHandler handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(
            http.User.Identity is { IsAuthenticated: true } ? Caller.From(http.User).SessionId : null,
            http.Request.Cookies[RefreshCookie],
            RequestOrigin.Of(http),
            cancellationToken);
        http.Response.Cookies.Delete(RefreshCookie, CookieFor(lifetime: null));
        return TypedResults.NoContent();
    }

    private static IResult Answer(HttpContext http, Result<SignedIn> result)
    {
        if (!result.IsSuccess)
        {
            return result.Failure.ToProblem();
        }

        var signedIn = result.Value;
        http.Response.Cookies.Append(RefreshCookie, signedIn.RefreshToken, CookieFor(signedIn.RefreshTokenLifetime));
        return TypedResults.Ok(signedIn.Body);
    }

    /// <summary>ADR-0013 §3. No Domain, so the cookie does not go to other hosts, not even to subdomains.</summary>
    private static CookieOptions CookieFor(TimeSpan? lifetime) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/v1/auth",
        MaxAge = lifetime,
    };

    /// <summary>Browsers send Origin with every POST, so a request without it is refused as well.</summary>
    private static async ValueTask<object?> RequireOwnOriginAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var expected = http.RequestServices.GetRequiredService<PublicOptions>().AppOrigin;
        return string.Equals(http.Request.Headers.Origin, expected, StringComparison.Ordinal)
            ? await next(context)
            : new Failure(
                FailureKind.Forbidden, "origin_not_allowed", "The request does not come from the web client.").ToProblem();
    }
}
