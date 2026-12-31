using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using ChatCore.Media.Application.Ports;
using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Media.Infrastructure;

/// <summary>Only operations that Garage and SeaweedFS support as well (ADR-0024).</summary>
internal sealed class S3ObjectStorage : IObjectStorage, IDisposable
{
    // Also in the policy, so that the storage never keeps a type a browser would open.
    private const string ContentType = "application/octet-stream";
    private const int CopyAttempts = 3;
    private readonly AmazonS3Client _client;
    private readonly AmazonS3Client _publicClient;
    private readonly string _bucket;

    public S3ObjectStorage(
        IOptions<ObjectStorageOptions> options, IOptions<PublicFilesOptions> publicOptions, ISecretSource secrets)
    {
        _bucket = options.Value.Buckets.Uploads;
        _client = S3Connection.Create(options.Value, StorageKey.Api, secrets, options.Value.Endpoint);
        // Signs only; it never connects.
        _publicClient = S3Connection.Create(options.Value, StorageKey.Api, secrets, publicOptions.Value.FilesUrl);
    }

    public UploadForm CreateUploadForm(string key, long sizeBytes, DateTimeOffset expiresAt)
    {
        var request = new CreatePresignedPostRequest { BucketName = _bucket, Key = key, Expires = expiresAt.UtcDateTime };
        request.Fields["Content-Type"] = ContentType;
        request.Conditions.Add(S3PostCondition.ExactMatch("Content-Type", ContentType));
        request.Conditions.Add(S3PostCondition.ContentLengthRange(sizeBytes, sizeBytes));
        var form = _publicClient.CreatePresignedPost(request);
        return new UploadForm(form.Url, new Dictionary<string, string>(form.Fields));
    }

    public Task<long?> CopyAsync(string key, string newKey, CancellationToken cancellationToken) => S3Connection.TryAsync(async () =>
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var version = await _client.GetObjectMetadataAsync(_bucket, key, cancellationToken);
                await _client.CopyObjectAsync(
                    new CopyObjectRequest
                    {
                        SourceBucket = _bucket,
                        SourceKey = key,
                        DestinationBucket = _bucket,
                        DestinationKey = newKey,
                        ETagToMatch = version.ETag, // The size is the one of this version.
                    },
                    cancellationToken);
                return (long?)version.ContentLength;
            }
            catch (AmazonS3Exception exception) when (exception.StatusCode is HttpStatusCode.NotFound)
            {
                return null;
            }
            catch (AmazonS3Exception exception)
                when (exception.StatusCode is HttpStatusCode.PreconditionFailed && attempt < CopyAttempts)
            {
                // Uploaded again in between.
            }
        }
    });

    public Task<byte[]> ReadAsync(string key, long offset, int length, CancellationToken cancellationToken) =>
        S3Connection.TryAsync(async () =>
        {
            using var response = await _client.GetObjectAsync(
                new GetObjectRequest
                {
                    BucketName = _bucket,
                    Key = key,
                    ByteRange = new ByteRange(offset, offset + length - 1),
                },
                cancellationToken);
            using var content = new MemoryStream();
            await response.ResponseStream.CopyToAsync(content, cancellationToken);
            return content.ToArray();
        });

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        S3Connection.TryAsync(() => _client.DeleteObjectAsync(_bucket, key, cancellationToken));

    public void Dispose()
    {
        _client.Dispose();
        _publicClient.Dispose();
    }
}
