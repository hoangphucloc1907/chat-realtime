namespace ChatCore.Presence.Application.Ports;

/// <param name="Changes">How many people came online or went offline, as far as others may be told.</param>
/// <param name="IsComplete">False when more people are due already.</param>
/// <param name="NextAt">When the next person is due, as far as is known now.</param>
internal sealed record Sweep(int Changes, bool IsComplete, DateTimeOffset? NextAt);

/// <summary>
/// Port PresenceStore (ADR-0011): who is online, shared by all gateways. A person is online while one of their connections
/// is alive; the state that others are told follows at most once in <c>PresenceRules.PauseBetweenChanges</c>. Every
/// operation is atomic, so it does not matter which gateway a connection belongs to, or how many end at the same moment.
/// </summary>
internal interface IPresenceStore
{
    /// <summary>Adds the connection or extends its life. True when the person is online for others because of it.</summary>
    Task<bool> SeeAsync(Guid userId, Guid connectionId, DateTimeOffset now);

    /// <summary>The connection ends after <c>PresenceRules.Grace</c>, unless its life ends earlier.</summary>
    Task CloseAsync(Guid userId, Guid connectionId, DateTimeOffset now);

    /// <summary>
    /// Settles the state of everybody whose connections have run out, or whose change had to wait. Every gateway does this
    /// for all people: so the end of a gateway that was killed is noticed by those that are left.
    /// </summary>
    Task<Sweep> SettleDueAsync(DateTimeOffset now);

    /// <summary>What <see cref="ILastSeenStore"/> does not have yet.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadUnsavedAsync(int count);

    /// <summary>After it was saved. A later time that has come since stays.</summary>
    Task RemoveUnsavedAsync(IReadOnlyDictionary<Guid, DateTimeOffset> saved);
}
