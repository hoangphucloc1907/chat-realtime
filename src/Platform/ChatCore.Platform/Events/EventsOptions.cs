using System.ComponentModel.DataAnnotations;

namespace ChatCore.Platform.Events;

internal sealed class EventsOptions
{
    public const string Section = "Events";

    /// <summary>Waiting time before the second attempt; it doubles with every further one, up to 5 minutes.</summary>
    [Range(1, 60_000)]
    public int RetryBaseMilliseconds { get; set; } = 1_000;

    /// <summary>After this time a handler is cancelled, and events of a consumer that disappeared are taken over.</summary>
    [Range(1, 3_600)]
    public int HandlerTimeoutSeconds { get; set; } = 30;
}
