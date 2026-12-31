using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using ChatCore.Media.Application.Ports;
using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Media.Infrastructure;

/// <summary>With the key of the worker, which may read uploads and write processed copies (ADR-0021 §3).</summary>
internal sealed class S3ProcessedFiles(IOptions<ObjectStorageOptions> options, ISecretSource secrets)
    : IProcessedFiles, IDisposable
{
    private readonly AmazonS3Client _client =
        S3Connection.Create(options.Value, StorageKey.Worker, secrets, options.Value.Endpoint);

    private readonly ObjectStorageBuckets _buckets = options.Value.Buckets;

    public Task<byte[]?> ReadUploadAsync(string key, CancellationToken cancellationToken) =>
        S3Connection.TryAsync(async () =>
        {
            try
            {
                using var response = await _client.GetObjectAsync(_buckets.Uploads, key, cancellationToken);
                using var content = new MemoryStream();
                await response.ResponseStream.CopyToAsync(content, cancellationToken);
                return content.ToArray();
            }
            catch (AmazonS3Exception exception) when (exception.StatusCode is HttpStatusCode.NotFound)
            {
                return null;
            }
        });

    public Task WriteAsync(string key, ReadOnlyMemory<byte> file, string mime, CancellationToken cancellationToken) =>
        S3Connection.TryAsync(async () =>
        {
            using var content = new MemoryStream(file.ToArray(), writable: false);
            return await _client.PutObjectAsync(
                new PutObjectRequest { BucketName = _buckets.Media, Key = key, InputStream = content, ContentType = mime },
                cancellationToken);
        });

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        S3Connection.TryAsync(() => _client.DeleteObjectAsync(_buckets.Media, key, cancellationToken));

    public void Dispose() => _client.Dispose();
}
