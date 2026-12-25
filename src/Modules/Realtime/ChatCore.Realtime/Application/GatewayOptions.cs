using System.ComponentModel.DataAnnotations;

namespace ChatCore.Realtime.Application;

/// <summary>Limits of a connection (realtime-protocol §8, §11, §12).</summary>
internal sealed class GatewayOptions
{
    public const string Section = "Gateway";

    [Range(1, 3600)]
    public int HelloTimeoutSeconds { get; set; } = 10;

    [Range(1, 3600)]
    public int IdleTimeoutSeconds { get; set; } = 60;

    [Range(1, 3600)]
    public int HeartbeatSeconds { get; set; } = 25;

    [Range(1, 100_000)]
    public int SendQueueFrames { get; set; } = 1000;
}
