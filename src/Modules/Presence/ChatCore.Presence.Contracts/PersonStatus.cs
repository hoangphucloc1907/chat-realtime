namespace ChatCore.Presence.Contracts;

/// <summary>What a viewer is told about a person: PresenceData in ws-frames.schema.json.</summary>
/// <param name="UserId">The person.</param>
/// <param name="Status"><c>online</c>, <c>offline</c> or <c>hidden</c>.</param>
/// <param name="LastSeenAt">Only with <c>offline</c>, and null when nothing is known.</param>
public sealed record PersonStatus(Guid UserId, string Status, DateTimeOffset? LastSeenAt);
