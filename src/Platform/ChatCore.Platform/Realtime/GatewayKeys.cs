namespace ChatCore.Platform.Realtime;

/// <summary>
/// The Valkey keys and entry fields through which the api and worker roles hand frames to the gateways (data-model §4,
/// ADR-0005). Messaging writes them and Realtime reads them; neither module references the other.
/// </summary>
public static class GatewayKeys
{
    /// <summary>Longer than any interruption after which a gateway still reads on from its last ID (ADR-0005 §4).</summary>
    public const int MaxStreamLength = 100_000;

    public static readonly TimeSpan FanoutDoneLifetime = TimeSpan.FromSeconds(60);

    public const string DataEpoch = "system:data_epoch";

    /// <summary>Comma-separated device IDs.</summary>
    public const string TargetsField = "targets";

    /// <summary>The complete WebSocket frame: serialised once, sent as it is to every target (CG-55).</summary>
    public const string PayloadField = "payload";

    public const string TraceParentField = "traceparent";

    /// <summary>When the API received the request, in Unix milliseconds, for chat_delivery_latency_seconds.</summary>
    public const string ReceivedAtField = "received_at";

    /// <summary>
    /// The capability a connection must have negotiated to get the frame; without this field every target gets it. Who has
    /// which one is known only to the gateway that holds the connection.
    /// </summary>
    public const string CapabilityField = "capability";

    /// <summary>In an entry that is no frame but tells the gateway to do something, such as <see cref="CloseSession"/>.</summary>
    public const string ControlField = "control";

    public const string CloseSession = "close_session";

    public const string SessionField = "session_id";

    public static string Stream(Guid gatewayId) => $"rt:gw:{gatewayId}";

    public static string Alive(Guid gatewayId) => $"rt:gw:{gatewayId}:alive";

    /// <summary>Exists for <see cref="FanoutDoneLifetime"/> after a message was handed to the gateways.</summary>
    public static string FanoutDone(Guid conversationId, long seq) => $"fanout:done:{conversationId}:{seq}";

    /// <summary>Set of the gateways that have, or had a moment ago, a connection of the session.</summary>
    public static string SessionGateways(Guid sessionId) => $"rt:session:{sessionId}";

    /// <summary>Hash of device ID → <see cref="Route"/>.</summary>
    public static string Routes(Guid userId) => $"rt:route:{userId}";
}

/// <summary>The gateway and the connection of a device, until <paramref name="ExpiresAt"/>.</summary>
public readonly record struct Route(Guid GatewayId, Guid ConnectionId, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"{GatewayId}|{ConnectionId}|{ExpiresAt.ToUnixTimeSeconds()}";

    public static Route? Parse(string? value)
    {
        return value?.Split('|') is [var gatewayId, var connectionId, var expiresAt]
            && Guid.TryParse(gatewayId, out var gateway)
            && Guid.TryParse(connectionId, out var connection)
            && long.TryParse(expiresAt, out var expires)
                ? new Route(gateway, connection, DateTimeOffset.FromUnixTimeSeconds(expires))
                : null;
    }
}
