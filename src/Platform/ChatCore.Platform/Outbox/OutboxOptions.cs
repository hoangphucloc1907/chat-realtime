using System.ComponentModel.DataAnnotations;

namespace ChatCore.Platform.Outbox;

internal sealed class OutboxOptions
{
    public const string Section = "Outbox";

    /// <summary>Replicas that must confirm an event with WAIT. 0: the local fsync is confirmed with WAITAOF.</summary>
    [Range(0, 10)]
    public int Replicas { get; set; }

    [Range(1, 60_000)]
    public int ConfirmTimeoutMilliseconds { get; set; } = 5_000;
}
