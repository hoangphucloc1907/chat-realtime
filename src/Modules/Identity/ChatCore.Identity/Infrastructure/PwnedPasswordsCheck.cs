using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using ChatCore.Identity.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatCore.Identity.Infrastructure;

internal sealed class BreachedPasswordOptions
{
    public const string Section = "BreachedPasswords";

    public string BaseUrl { get; set; } = "https://api.pwnedpasswords.com";

    public int TimeoutMilliseconds { get; set; } = 3_000;
}

internal sealed class BreachedPasswordOptionsValidator : IValidateOptions<BreachedPasswordOptions>
{
    public ValidateOptionsResult Validate(string? name, BreachedPasswordOptions options)
    {
        var errors = new List<string>();
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var url)
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
        {
            errors.Add("BreachedPasswords__BaseUrl must be an https URL (http only for this machine).");
        }

        if (options.TimeoutMilliseconds is < 100 or > 30_000)
        {
            errors.Add("BreachedPasswords__TimeoutMilliseconds must be between 100 and 30000.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>
/// The range API of Pwned Passwords (haveibeenpwned.com/API/v3#PwnedPasswords). It learns only the first five characters
/// of the SHA-1 hash and answers with the rest of all hashes that begin with them. With Add-Padding the size of the
/// answer does not give the prefix away either; padding has a count of 0.
/// </summary>
internal sealed partial class PwnedPasswordsCheck(IHttpClientFactory clients, ILogger<PwnedPasswordsCheck> logger)
    : IBreachedPasswordCheck
{
    public const string HttpClientName = "pwned-passwords";
    private const int PrefixLength = 5;
    private const int SuffixLength = 35;

    /// <summary>An answer has about 800 to 1,000 lines of 40 characters.</summary>
    private const int MaxResponseBytes = 1024 * 1024;

    private static readonly ActivitySource _activities = new("ChatCore.Identity.BreachedPasswords");

    public static void Configure(HttpClient client, BreachedPasswordOptions options)
    {
        client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        client.Timeout = TimeSpan.FromMilliseconds(options.TimeoutMilliseconds);
        client.MaxResponseContentBufferSize = MaxResponseBytes;
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("pwned-passwords-client", "1.0"));
        client.DefaultRequestHeaders.Add("Add-Padding", "true");
    }

    public async Task<BreachCheck> CheckAsync(string password, CancellationToken cancellationToken)
    {
        // The name says nothing about the request: the prefix is a part of the password's hash (NFR-030).
        using var activity = _activities.StartActivity("check breached password", ActivityKind.Client);
#pragma warning disable CA5350 // Required by the service, which publishes SHA-1 hashes. Passwords are stored with Argon2id.
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
        try
        {
            using var client = clients.CreateClient(HttpClientName);
            var answer = await client.GetStringAsync(
                new Uri($"range/{hash[..PrefixLength]}", UriKind.Relative), cancellationToken);
            if (Find(hash[PrefixLength..], answer) is { } count)
            {
                return count > 0 ? BreachCheck.Breached : BreachCheck.NotFound;
            }

            LogUnavailable(logger, "UnexpectedAnswer");
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Not the exception itself: its message could name the URL.
            LogUnavailable(logger, exception.GetType().Name);
        }

        activity?.SetStatus(ActivityStatusCode.Error);
        return BreachCheck.Unavailable;
    }

    /// <summary>How often the password was seen, or null when this is not an answer of the service.</summary>
    private static long? Find(string suffix, string answer)
    {
        long found = 0;
        var isEmpty = true;
        foreach (var line in answer.AsSpan().EnumerateLines())
        {
            if (line.IsEmpty)
            {
                continue;
            }

            if (line.Length < SuffixLength + 2 || line[SuffixLength] != ':'
                || !long.TryParse(line[(SuffixLength + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                return null;
            }

            isEmpty = false;
            if (line[..SuffixLength].Equals(suffix, StringComparison.OrdinalIgnoreCase))
            {
                found = count;
            }
        }

        // There is no prefix without breached passwords, so an empty answer is not one either.
        return isEmpty ? null : found;
    }

    [LoggerMessage(LogLevel.Warning, "The breached password service gives no usable answer: {ErrorType}")]
    private static partial void LogUnavailable(ILogger logger, string errorType);
}
