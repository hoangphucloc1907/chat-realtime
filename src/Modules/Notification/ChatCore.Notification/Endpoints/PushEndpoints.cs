using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Notification.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Notification.Endpoints;

// Only the fields a client may set (SEC-002).
internal sealed record SubscribeRequest(string? Endpoint, SubscriptionKeys? Keys)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record SubscriptionKeys(string? P256dh, string? Auth);

internal sealed record PublicKeyView(string PublicKey);

internal sealed record SubscriptionView(Guid Id);

/// <summary>Always the person, the device and the session of the access token.</summary>
internal static class PushEndpoints
{
    private const string Route = "/v1/push/subscriptions";

    public static void MapPush(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/push/vapid-public-key", ReadKeyAsync);
        endpoints.MapPost(Route, SubscribeAsync);
        endpoints.MapDelete(Route + "/{subscription_id:guid}", UnsubscribeAsync);
    }

    private static async Task<IResult> ReadKeyAsync(ReadPublicKeyHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(cancellationToken);
        return result.IsSuccess ? TypedResults.Json(new PublicKeyView(result.Value)) : result.Failure.ToProblem();
    }

    private static async Task<IResult> SubscribeAsync(
        SubscribeRequest request,
        ClaimsPrincipal user,
        SubscribeHandler handler,
        NotificationMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(Route, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            Caller.From(user), request.Endpoint, request.Keys?.P256dh, request.Keys?.Auth, cancellationToken);
        return result.IsSuccess
            ? TypedResults.Json(new SubscriptionView(result.Value), statusCode: StatusCodes.Status201Created)
            : result.Failure.ToProblem();
    }

    private static async Task<IResult> UnsubscribeAsync(
        Guid subscription_id, ClaimsPrincipal user, UnsubscribeHandler handler, CancellationToken cancellationToken)
    {
        var failure = await handler.HandleAsync(Caller.From(user), subscription_id, cancellationToken);
        return failure is null ? TypedResults.NoContent() : failure.ToProblem();
    }
}
