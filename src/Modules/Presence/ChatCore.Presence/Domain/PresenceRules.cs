namespace ChatCore.Presence.Domain;

/// <summary>The times of ADR-0011 and message-flows F08.</summary>
internal static class PresenceRules
{
    /// <summary>A connection without a sign of life for this long is gone. The client gives one every 25 s.</summary>
    public static readonly TimeSpan ConnectionLifetime = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a closed connection still counts, because the client often comes back at once: a page that reloads, or a
    /// gateway that restarts. Together with <see cref="SweepInterval"/> well below the 10 s of FR-062.
    /// </summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

    /// <summary>At most one change per person in this time; the last state wins (ADR-0011 §4).</summary>
    public static readonly TimeSpan PauseBetweenChanges = TimeSpan.FromSeconds(10);

    /// <summary>How often "last seen" is stored while somebody stays online (ADR-0011 §2).</summary>
    public static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// After Valkey was away for longer than this, connections of all gateways may have run out: the last ping can be 25 s
    /// older than the interruption.
    /// </summary>
    public static readonly TimeSpan ShortInterruption = TimeSpan.FromSeconds(30);

    /// <summary>The longest time until a gateway looks for people whose state is due.</summary>
    public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);
}
