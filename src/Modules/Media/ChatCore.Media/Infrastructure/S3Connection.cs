using Amazon.Runtime;
using Amazon.S3;
using ChatCore.Media.Application.Ports;
using ChatCore.Platform.Configuration;

namespace ChatCore.Media.Infrastructure;

/// <summary>The names of the secrets with the key of a role; each role has a key of its own (ADR-0021 §3).</summary>
internal sealed record StorageKey(string AccessKey, string SecretKey)
{
    public static readonly StorageKey Api = new("objectstore_api_access_key", "objectstore_api_secret_key");
    public static readonly StorageKey Worker = new("objectstore_worker_access_key", "objectstore_worker_secret_key");
}

/// <summary>What all adapters of the storage have in common.</summary>
internal static class S3Connection
{
    public static AmazonS3Client Create(ObjectStorageOptions options, StorageKey key, ISecretSource secrets, string url) => new(
        new BasicAWSCredentials(secrets.Find(key.AccessKey), secrets.Find(key.SecretKey)),
        new AmazonS3Config
        {
            ServiceURL = url,
            AuthenticationRegion = options.Region,
            ForcePathStyle = true,
            // The checksums that the SDK adds by itself are not part of every S3-compatible storage.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            Timeout = TimeSpan.FromSeconds(10),
            MaxErrorRetry = 1,
        });

    public static async Task<T> TryAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception exception)
            when (exception is AmazonServiceException or AmazonClientException or HttpRequestException or TimeoutException or IOException)
        {
            throw new ObjectStorageException("The object storage did not do what it was asked for.", exception);
        }
    }
}
