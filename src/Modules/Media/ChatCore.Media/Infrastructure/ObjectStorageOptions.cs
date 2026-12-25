using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Media.Infrastructure;

internal sealed class ObjectStorageOptions
{
    public const string Section = "ObjectStorage";
    public const string AccessKeySecret = "objectstore_api_access_key";
    public const string SecretKeySecret = "objectstore_api_secret_key";

    /// <summary>How the application reaches the storage.</summary>
    public string Endpoint { get; set; } = "";

    public string Region { get; set; } = "";

    public ObjectStorageBuckets Buckets { get; set; } = new();
}

internal sealed class ObjectStorageBuckets
{
    public string Uploads { get; set; } = "uploads";
}

/// <summary>The settings under <c>Public</c> that concern files.</summary>
internal sealed class PublicFilesOptions
{
    public const string Section = "Public";

    /// <summary>How browsers reach the storage.</summary>
    public string FilesUrl { get; set; } = "";

    public string AppUrl { get; set; } = "";
}

internal sealed class ObjectStorageOptionsValidator(ISecretSource secrets) : IValidateOptions<ObjectStorageOptions>
{
    public ValidateOptionsResult Validate(string? name, ObjectStorageOptions options)
    {
        var errors = new List<string>();
        if (!Origins.IsOrigin(options.Endpoint))
        {
            errors.Add("ObjectStorage__Endpoint must be an http or https URL without a path.");
        }

        if (string.IsNullOrWhiteSpace(options.Region))
        {
            errors.Add("ObjectStorage__Region is required.");
        }

        errors.AddRange(((string[])[ObjectStorageOptions.AccessKeySecret, ObjectStorageOptions.SecretKeySecret])
            .Where(secret => secrets.Find(secret) is null)
            .Select(secret => $"The secret {secret} is missing."));
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

internal sealed class PublicFilesOptionsValidator : IValidateOptions<PublicFilesOptions>
{
    public ValidateOptionsResult Validate(string? name, PublicFilesOptions options)
    {
        if (!Origins.IsOrigin(options.FilesUrl))
        {
            return ValidateOptionsResult.Fail("Public__FilesUrl must be an http or https URL without a path.");
        }

        // A file that a browser shows there must not be able to act as the application (ADR-0012 §6, TH-06).
        return Uri.TryCreate(options.AppUrl, UriKind.Absolute, out var app) && Origins.Of(app) == Origins.Of(new Uri(options.FilesUrl))
            ? ValidateOptionsResult.Fail("Public__FilesUrl must be another origin than Public__AppUrl.")
            : ValidateOptionsResult.Success;
    }
}

internal static class Origins
{
    public static bool IsOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
        && url.PathAndQuery == "/" && url.Fragment.Length == 0 && url.UserInfo.Length == 0;

    public static string Of(Uri url) => url.GetLeftPart(UriPartial.Authority);
}
