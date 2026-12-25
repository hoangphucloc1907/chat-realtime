using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Media.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace ChatCore.Media.Endpoints;

// Only the fields a client may set (SEC-002), all optional so that a missing one is reported by name.
internal sealed record CreateAttachmentRequest(string? Name, long? SizeBytes, string? Mime, string? Purpose)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal static class AttachmentEndpoints
{
    public static void MapAttachments(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(CreateAttachmentHandler.Route, CreateAsync);
        endpoints.MapPost(CreateAttachmentHandler.Route + "/{attachment_id:guid}/complete", CompleteAsync);
    }

    private static async Task<IResult> CreateAsync(
        CreateAttachmentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        ClaimsPrincipal user,
        CreateAttachmentHandler handler,
        MediaMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(CreateAttachmentHandler.Route, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            new CreateAttachmentCommand(
                Caller.From(user), request.Name, request.SizeBytes, request.Mime, request.Purpose, idempotencyKey),
            cancellationToken);
        return result.IsSuccess
            ? TypedResults.Json(result.Value, statusCode: StatusCodes.Status201Created)
            : result.Failure.ToProblem();
    }

    private static async Task<IResult> CompleteAsync(
        Guid attachment_id, ClaimsPrincipal user, CompleteAttachmentHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new CompleteAttachmentCommand(Caller.From(user), attachment_id), cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }
}
