using ChatCore.Media.Domain;

namespace ChatCore.Media.Application.Ports;

/// <param name="Width">Of one frame, after the orientation was applied.</param>
/// <param name="Height">The same.</param>
/// <param name="File">Of the same type, without metadata.</param>
/// <param name="Thumbnail">One still frame, as WebP.</param>
internal sealed record ProcessedImage(int Width, int Height, ReadOnlyMemory<byte> File, ReadOnlyMemory<byte> Thumbnail);

/// <summary>The picture, or a reason of <see cref="RejectReason"/>.</summary>
internal readonly record struct ImageResult(ProcessedImage? Image, string? RejectReason);

/// <summary>Port ImageProcessor (ADR-0012 §4): decodes a picture that nobody trusts and writes it anew.</summary>
internal interface IImageProcessor
{
    /// <summary>
    /// Always ends within a limit of its own; then the reason is <see cref="RejectReason.TooSlow"/>, which can also be the
    /// fault of the computer. A file that crashes the decoder is an answer like any other. Throws only when the decoder
    /// cannot be started, which says nothing about the file.
    /// </summary>
    Task<ImageResult> ProcessAsync(
        ReadOnlyMemory<byte> file, string mime, ThumbnailSize thumbnail, CancellationToken cancellationToken);
}
