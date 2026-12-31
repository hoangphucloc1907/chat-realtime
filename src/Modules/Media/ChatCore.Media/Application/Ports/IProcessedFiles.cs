namespace ChatCore.Media.Application.Ports;

/// <summary>
/// Port ObjectStorage as the worker sees it (extensibility §1, ADR-0021 §3): it reads what was uploaded and writes the
/// processed copies, and may do nothing else.
/// </summary>
internal interface IProcessedFiles
{
    /// <summary>A whole uploaded file; null when it is not there any more.</summary>
    /// <exception cref="ObjectStorageException">The storage does not answer or refuses.</exception>
    Task<byte[]?> ReadUploadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Takes the place of what is there under this key.</summary>
    /// <exception cref="ObjectStorageException">The storage does not answer or refuses.</exception>
    Task WriteAsync(string key, ReadOnlyMemory<byte> file, string mime, CancellationToken cancellationToken);

    /// <summary>A processed copy. Also succeeds when there is none.</summary>
    /// <exception cref="ObjectStorageException">The storage does not answer or refuses.</exception>
    Task DeleteAsync(string key, CancellationToken cancellationToken);
}
