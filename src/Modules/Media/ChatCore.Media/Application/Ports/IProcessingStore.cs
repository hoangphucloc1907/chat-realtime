using ChatCore.Media.Domain;

namespace ChatCore.Media.Application.Ports;

/// <summary>Where the processed copies are, and how large the picture is.</summary>
internal sealed record ProcessedCopy(string Key, string ThumbnailKey, int Width, int Height, long SizeBytes);

/// <summary>What happens to a file between its upload and its use. Each change happens once and writes its event.</summary>
internal interface IProcessingStore
{
    Task<Attachment?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>From uploaded to ready. False when it is not uploaded any more. Files that are no pictures have no copy.</summary>
    Task<bool> MarkReadyAsync(Guid id, ProcessedCopy? copy, string scanStatus, CancellationToken cancellationToken);

    /// <summary>The processing took too long. Returns how often that has happened.</summary>
    Task<int> CountTimeoutAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>From uploaded to rejected. False when it is not uploaded any more.</summary>
    Task<bool> RejectAsync(Guid id, string reason, string scanStatus, CancellationToken cancellationToken);
}

/// <summary>An uploaded file that nobody needs any more.</summary>
internal readonly record struct Leftover(Guid Id, string ObjectKey);

/// <summary>For the role that may delete uploads.</summary>
internal interface ILeftoverStore
{
    /// <summary>
    /// Uploads that were refused or that a processed copy has replaced. <paramref name="delete"/> gets each of them; when
    /// it throws, all of them come again. Several processes share the work. Returns how many there were.
    /// </summary>
    Task<int> DeleteAsync(int count, Func<Leftover, Task> delete, CancellationToken cancellationToken);
}
