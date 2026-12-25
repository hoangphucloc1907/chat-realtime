using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Messaging.Application;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Messaging.Endpoints;

// Only the fields a client may set (SEC-002), all optional so that a missing one is reported by name.
internal sealed record AddMembersRequest(IReadOnlyList<Guid>? UserIds)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

// As above: a missing field is reported by name.
internal sealed record ChangeRoleRequest(string? Role)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class MemberEndpoints
{
    private const string Route = "/v1/conversations/{conversation_id:guid}/members";
    private const string MemberRoute = Route + "/{user_id:guid}";

    public static void MapMembers(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, ListAsync);
        endpoints.MapPost(Route, AddAsync);
        endpoints.MapPatch(MemberRoute, ChangeRoleAsync);
        endpoints.MapDelete(MemberRoute, RemoveAsync);
    }

    private static async Task<IResult> ListAsync(
        Guid conversation_id,
        string? cursor,
        int? limit,
        ClaimsPrincipal user,
        ListMembersHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new ListMembersQuery(Caller.From(user), conversation_id, cursor, limit), cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }

    private static async Task<IResult> AddAsync(
        Guid conversation_id,
        AddMembersRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        ClaimsPrincipal user,
        AddMembersHandler handler,
        MessagingMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(Route, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            new AddMembersCommand(Caller.From(user), conversation_id, request.UserIds, idempotencyKey),
            cancellationToken);
        return result.IsSuccess
            ? TypedResults.Json(result.Value.Body, statusCode: result.Value.StatusCode)
            : result.Failure.ToProblem();
    }

    private static async Task<IResult> ChangeRoleAsync(
        Guid conversation_id,
        Guid user_id,
        ChangeRoleRequest request,
        ClaimsPrincipal user,
        HttpContext context,
        ChangeRoleHandler handler,
        MessagingMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(MemberRoute, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            new ChangeRoleCommand(Caller.From(user), conversation_id, user_id, request.Role, RequestOrigin.Of(context)),
            cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }

    private static async Task<IResult> RemoveAsync(
        Guid conversation_id,
        Guid user_id,
        ClaimsPrincipal user,
        HttpContext context,
        RemoveMemberHandler handler,
        CancellationToken cancellationToken)
    {
        var failure = await handler.HandleAsync(
            new RemoveMemberCommand(Caller.From(user), conversation_id, user_id, RequestOrigin.Of(context)),
            cancellationToken);
        return failure is null ? TypedResults.NoContent() : failure.ToProblem();
    }
}
