using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Media.Application;

/// <summary>GET /v1/attachments/{id}.</summary>
internal sealed class ReadAttachmentHandler(FileRights access)
{
    public async Task<Result<AttachmentInfo>> HandleAsync(Caller reader, Guid id, CancellationToken cancellationToken) =>
        await access.FindReadableAsync(reader, [id], cancellationToken) is [var file]
            ? AttachmentInfos.Of(file)
            : Failure.NotFound;
}

/// <summary>One file that somebody wants to have.</summary>
/// <param name="AttachmentId">The file.</param>
/// <param name="Variant"><c>original</c> or <c>thumbnail</c>.</param>
/// <param name="IsDownload">To be saved, not shown. Files that are no pictures are always saved (TH-06).</param>
internal sealed record WantedFile(Guid? AttachmentId, string? Variant, bool? IsDownload);

internal sealed record FileLink(AttachmentInfo Attachment, string Variant, string? Url, DateTime? ExpiresAt);

internal sealed record FileLinks(IReadOnlyList<FileLink> Items);

/// <summary>
/// Links to the storage for several files at once (FR-044, ADR-0012 §6). Whoever has such a link can use it until it
/// expires, so it lives for a short time only.
/// </summary>
internal sealed class CreateLinksHandler(
    IFeatureFlags flags, FileRights access, IObjectStorage storage, IRateLimiter limiter, TimeProvider time)
{
    public const string Flag = "media.downloads";
    public const string Original = "original";
    public const string Thumbnail = "thumbnail";
    private const int MaxItems = 50;

    public static Failure NotReady { get; } = new(
        FailureKind.Conflict, "attachment.not_ready", "The file is still being processed, or could not be.");

    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(5);

    public async Task<Result<FileLinks>> HandleAsync(
        Caller reader, IReadOnlyList<WantedFile>? wanted, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        if (wanted is not { Count: >= 1 and <= MaxItems })
        {
            return Failure.Invalid("/items", "invalid_length", $"Between 1 and {MaxItems} files.");
        }

        for (var index = 0; index < wanted.Count; index++)
        {
            if (wanted[index]?.AttachmentId is null)
            {
                return Failure.Required($"/items/{index}/attachment_id");
            }

            if (wanted[index].Variant is not (null or Original or Thumbnail))
            {
                return Failure.Invalid($"/items/{index}/variant", "unknown", "The variant is original or thumbnail.");
            }
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.FileLinksPerUser, reader.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        var readable = (await access.FindReadableAsync(
            reader, [.. wanted.Select(item => item.AttachmentId!.Value).Distinct()], cancellationToken)).ToDictionary(file => file.Id);
        var expiresAt = time.GetUtcNow() + _lifetime;
        return new FileLinks([.. wanted
            .Where(item => readable.ContainsKey(item.AttachmentId!.Value))
            .Select(item =>
            {
                var (file, variant) = (readable[item.AttachmentId!.Value], item.Variant ?? Original);
                var url = FindStored(file, variant, item.IsDownload ?? false) is { } stored
                    ? storage.CreateDownloadLink(stored, expiresAt)
                    : null;
                return new FileLink(AttachmentInfos.Of(file), variant, url, url is null ? null : expiresAt.UtcDateTime);
            })]);
    }

    /// <summary>
    /// Null while there is nothing that others may have. The upload of a picture never counts: it has the metadata (FR-043).
    /// </summary>
    private static StoredFile? FindStored(Attachment file, string variant, bool isDownload) => file switch
    {
        { Status: not AttachmentStatus.Ready } => null,
        { ThumbnailKey: { } key } when variant == Thumbnail => new StoredFile(IsProcessed: true, key, "image/webp", null),
        _ when variant == Thumbnail => null,
        { ProcessedKey: { } key } => new StoredFile(IsProcessed: true, key, file.Mime, isDownload ? file.Name : null),
        _ when FileTypes.IsImage(file.Mime) => null,
        _ => new StoredFile(IsProcessed: false, file.ObjectKey, "application/octet-stream", file.Name),
    };
}
