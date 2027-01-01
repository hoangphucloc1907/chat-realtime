namespace ChatCore.Notification.Application.Ports;

/// <param name="Payload">What the Service Worker reads. Message content: never log it.</param>
/// <param name="Topic">Of two pushes with the same one that wait at the push service only the newer is delivered.</param>
/// <param name="Lifetime">How long the push service keeps it for a browser that is away.</param>
internal sealed record PushContent(byte[] Payload, string Topic, TimeSpan Lifetime)
{
    public override string ToString() => nameof(PushContent);
}

internal enum PushOutcome
{
    Sent,

    /// <summary>The browser does not exist any more (404, 410): the subscription has to be deleted.</summary>
    Gone,

    /// <summary>The push service refuses our key (401, 403): our mistake, never that of the subscription.</summary>
    Unauthorized,

    /// <summary>Too many requests (429).</summary>
    RateLimited,

    /// <summary>The push service does not want this push (other 3xx and 4xx). Another attempt would not help.</summary>
    Rejected,

    /// <summary>No answer in time, or 5xx.</summary>
    Failed,

    /// <summary>Not sent: this push service fails all the time, or has enough to do. Others are not affected.</summary>
    Busy,

    /// <summary>Not sent: the host is not on the list of push services any more (INV-40).</summary>
    NotAllowed,
}

internal readonly record struct PushResult(PushOutcome Outcome, TimeSpan? RetryAfter = null);

/// <summary>Port PushProvider (extensibility §1): delivers to one browser. Never throws because of the push service.</summary>
internal interface IPushProvider
{
    Task<PushResult> SendAsync(PushAddress address, PushContent content, CancellationToken cancellationToken);
}
