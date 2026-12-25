namespace ChatCore.Realtime.Application.Ports;

/// <summary>What the worker tells the gateways.</summary>
internal interface IGatewayControl
{
    /// <summary>To every gateway that has a connection of the session; throws when that is not certain.</summary>
    Task CloseSessionAsync(Guid sessionId, CancellationToken cancellationToken);
}
