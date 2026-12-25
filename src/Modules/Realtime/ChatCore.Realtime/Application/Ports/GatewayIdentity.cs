namespace ChatCore.Realtime.Application.Ports;

/// <summary>This process as the target of routes. A new ID on every start (ADR-0005 §8).</summary>
internal sealed record GatewayIdentity(Guid Id);
