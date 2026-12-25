using System.ComponentModel.DataAnnotations;

namespace ChatCore.Messaging.Application;

internal sealed class MessagingOptions
{
    public const string Section = "Messaging";

    /// <summary>The limit for each before_persist hook; after it the request fails with a retryable 503.</summary>
    [Range(1, 30_000)]
    public int HookTimeoutMilliseconds { get; set; } = 1_000;
}
