using System.ComponentModel.DataAnnotations;

namespace ChatCore.Realtime.Application;

/// <summary>Who may connect, and the limits of a connection (realtime-protocol §2, §8, §11, §12).</summary>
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

    [Range(1, 3600)]
    public int HeartbeatSeconds { get; set; } = 25;

    [Range(1, 100_000)]
    public int SendQueueFrames { get; set; } = 1000;

    public bool Allows(string origin) => Origins.Contains(origin, StringComparer.Ordinal);
}
