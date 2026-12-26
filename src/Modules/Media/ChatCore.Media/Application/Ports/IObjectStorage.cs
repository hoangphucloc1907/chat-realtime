namespace ChatCore.Media.Application.Ports;

/// <summary>What a browser sends as <c>multipart/form-data</c>, with the file as the last field.</summary>
internal sealed record UploadForm(string Url, IReadOnlyDictionary<string, string> Fields);

/// <summary>Port ObjectStorage (extensibility §1, ADR-0012), for the private bucket with uploaded files.</summary>
internal interface IObjectStorage
{
    /// <summary>
    /// A form with which anybody who has it can store a file of exactly this size under this key, as often as they like
    /// until it expires.
    /// </summary>
    UploadForm CreateUploadForm(string key, long sizeBytes, DateTimeOffset expiresAt);

    /// <summary>Copies one version of an object and returns its size; null when there is no object.</summary>
    /// <exception cref="ObjectStorageException">The storage does not answer or refuses.</exception>
    Task<long?> CopyAsync(string key, string newKey, CancellationToken cancellationToken);

    /// <summary>At most <paramref name="length"/> bytes from <paramref name="offset"/> on.</summary>
    /// <exception cref="ObjectStorageException">The storage does not answer or refuses.</exception>
    Task<byte[]> ReadAsync(string key, long offset, int length, CancellationToken cancellationToken);

    /// <summary>Also succeeds when there is no such object.</summary>
    /// <exception cref="ObjectStorageException">The storage does not answer or refuses.</exception>
    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

/// <summary>The storage did not do what it was asked for; trying again may help.</summary>
internal sealed class ObjectStorageException(string message, Exception inner) : Exception(message, inner);
