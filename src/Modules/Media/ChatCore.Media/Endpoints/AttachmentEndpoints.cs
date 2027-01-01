using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Media.Application;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;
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

internal sealed record CreateLinksRequest(IReadOnlyList<WantedFileRequest?>? Items)
{
    /// <summary>Ignored, only counted (ADR-0016).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}

internal sealed record WantedFileRequest(Guid? AttachmentId, string? Variant, bool? Download);

internal static class AttachmentEndpoints
{
    private const string LinksRoute = CreateAttachmentHandler.Route + "/links";

    public static void MapAttachments(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(CreateAttachmentHandler.Route, CreateAsync);
        endpoints.MapPost(CreateAttachmentHandler.Route + "/{attachment_id:guid}/complete", CompleteAsync);
        endpoints.MapGet(CreateAttachmentHandler.Route + "/{attachment_id:guid}", ReadAsync);
        endpoints.MapGet(CreateAttachmentHandler.Route + "/{attachment_id:guid}/download", DownloadAsync);
        endpoints.MapPost(LinksRoute, CreateLinksAsync);
    }

    private static async Task<IResult> ReadAsync(
        Guid attachment_id, ClaimsPrincipal user, ReadAttachmentHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(Caller.From(user), attachment_id, cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
    }

    /// <summary>For one file, as a redirect. A page cannot use it for a picture, because it has to send its token.</summary>
    private static async Task<IResult> DownloadAsync(
        Guid attachment_id, string? variant, ClaimsPrincipal user, CreateLinksHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            Caller.From(user), [new WantedFile(attachment_id, variant, IsDownload: false)], cancellationToken);
        return !result.IsSuccess
            ? (result.Failure.Field == "/items/0/variant" ? result.Failure with { Field = "/variant" } : result.Failure).ToProblem()
            : result.Value.Items switch
            {
                [{ Url: { } url }] => TypedResults.Redirect(url),
                [_] => CreateLinksHandler.NotReady.ToProblem(),
                _ => Failure.NotFound.ToProblem(),
            };
    }

    private static async Task<IResult> CreateLinksAsync(
        CreateLinksRequest request,
        ClaimsPrincipal user,
        CreateLinksHandler handler,
        MediaMetrics metrics,
        CancellationToken cancellationToken)
    {
        metrics.CountUnknownFields(LinksRoute, request.UnknownFields?.Count ?? 0);
        var result = await handler.HandleAsync(
            Caller.From(user),
            request.Items?.Select(item => new WantedFile(item?.AttachmentId, item?.Variant, item?.Download)).ToList(),
            cancellationToken);
        return result.IsSuccess ? TypedResults.Json(result.Value) : result.Failure.ToProblem();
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
