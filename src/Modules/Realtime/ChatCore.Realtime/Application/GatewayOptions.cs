using System.ComponentModel.DataAnnotations;

namespace ChatCore.Realtime.Application;

/// <summary>Who may connect, and the limits of the gateway and of each connection (realtime-protocol §2, §8, §11, §12).</summary>
internal sealed class GatewayOptions
{
    public const string Section = "Gateway";

    /// <summary>The web clients that may open a WebSocket, separated by commas, as a browser writes them in Origin.</summary>
    public string AllowedOrigins { get; set; } = "";

    public bool HasValidOrigins => Origins is { Length: > 0 } origins && origins.All(origin =>
        Uri.TryCreate(origin, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
        && url.GetLeftPart(UriPartial.Authority) == origin);

    private string[] Origins =>
        AllowedOrigins.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    [Range(1, 3600)]
    public int HelloTimeoutSeconds { get; set; } = 10;

    [Range(1, 3600)]
    public int IdleTimeoutSeconds { get; set; } = 60;

    /// <summary>Not longer: with every ping the gateway notes who has the page in front of them, and that counts for 30 s (BR-020).</summary>
    [Range(1, 25)]
    public int HeartbeatSeconds { get; set; } = 25;

    /// <summary>What may wait for one client, with the frame that is being sent; beyond either limit it is closed.</summary>
    [Range(1, 100_000)]
    public int SendQueueFrames { get; set; } = 1000;

    /// <summary>At least the largest frame (realtime-protocol §12), or a client that keeps up could not get that one.</summary>
    [Range(64 * 1024, 1024 * 1024 * 1024)]
    public int SendQueueBytes { get; set; } = 1024 * 1024;

    /// <summary>Above 90% of it the gateway reports that it is not ready, so new connections go to others (FM-05).</summary>
    [Range(1, 1_000_000)]
    public int MaxConnections { get; set; } = 20_000;

    /// <summary>Older clients have to reload the application (ADR-0016). Empty: every version may connect.</summary>
    public string MinClientVersion { get; set; } = "";

    public bool HasValidMinClientVersion => MinClientVersion.Length == 0 || ClientVersion.Parse(MinClientVersion) is not null;

    /// <summary>A version that cannot be read counts as too old, but only when there is a minimum.</summary>
    public bool Supports(string clientVersion) =>
        MinClientVersion.Length == 0
        || (ClientVersion.Parse(clientVersion) is { } version && version >= ClientVersion.Parse(MinClientVersion));

    public bool Allows(string origin) => Origins.Contains(origin, StringComparer.Ordinal);
}
