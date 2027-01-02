namespace ChatCore.Notification.Domain;

/// <summary>The times of BR-020. The second look is as long after a message as somebody counts as active.</summary>
internal sealed record PushRules(TimeSpan SecondLook, TimeSpan Pause)
{
    /// <summary>An older message gives no push, also after the worker was down (FM-07).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>As long as somebody counts as active (IPresenceQuery); BR-020 has one number for both.</summary>
    public static readonly TimeSpan ActiveFor = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The person has seen what was sent until then: the page was visible afterwards. That holds however late somebody looks,
    /// also after the worker was down. What is younger than the time for the second look is decided at that one.
    /// </summary>
    /// <param name="lastVisible">Null when nobody knows, or when it was long ago.</param>
    /// <param name="now">The time of the look.</param>
    public DateTimeOffset SeenUntil(DateTimeOffset? lastVisible, DateTimeOffset now)
    {
        var oldEnough = now - SecondLook;
        return lastVisible is not { } last ? DateTimeOffset.UnixEpoch : last < oldEnough ? last : oldEnough;
    }
}

/// <summary>What is known about somebody in a conversation at the moment of a look.</summary>
/// <param name="IsMuted">By the person, now.</param>
/// <param name="IsActive">The page was visible on one of their devices within the last 30 s.</param>
/// <param name="NewestSeq">The newest message they have not read; null when there is none that may still be pushed.</param>
/// <param name="LastBefore">The largest seq among those that they have seen (<see cref="PushRules.SeenUntil"/>); 0 when there is none.</param>
/// <param name="FirstAfter">When the first one after these was sent; null when they have seen all.</param>
/// <param name="LastPushAt">The last push for this person and conversation.</param>
internal sealed record PushSituation(
    bool IsMuted, bool IsActive, long? NewestSeq, long LastBefore, DateTimeOffset? FirstAfter, DateTimeOffset? LastPushAt);

internal enum PushVerdict
{
    /// <summary>There is nothing to say, or the person does not want to hear it.</summary>
    Nothing,

    /// <summary>Look again at <see cref="PushDecision.LookAgainAt"/>.</summary>
    Later,

    Send,
}

/// <param name="Verdict">What to do now.</param>
/// <param name="DoneSeq">Up to here nobody has to be told any more; null: as before.</param>
/// <param name="LookAgainAt">Null when nothing is left.</param>
internal readonly record struct PushDecision(PushVerdict Verdict, long? DoneSeq = null, DateTimeOffset? LookAgainAt = null)
{
    /// <summary>
    /// BR-020. Nobody is told what they have seen: the page was visible after it had arrived. For whoever is active now the
    /// other ones are decided when they are 30 s old. Whoever is not active is told at once, but at most once in 10 s; what
    /// comes in between is told when these are over.
    /// </summary>
    public static PushDecision For(PushSituation it, PushRules rules, DateTimeOffset now)
    {
        if (it.NewestSeq is not { } newest)
        {
            return new PushDecision(PushVerdict.Nothing);
        }

        if (it.IsMuted)
        {
            // Also what came before: turning them on again must not bring it back.
            return new PushDecision(PushVerdict.Nothing, newest);
        }

        long? seen = it.LastBefore > 0 ? it.LastBefore : null;
        if (it.FirstAfter is not { } first)
        {
            return new PushDecision(PushVerdict.Nothing, seen);
        }

        if (it.IsActive)
        {
            return new PushDecision(PushVerdict.Later, seen, first + rules.SecondLook);
        }

        return it.LastPushAt + rules.Pause is { } allowed && allowed > now
            ? new PushDecision(PushVerdict.Later, DoneSeq: null, allowed)
            : new PushDecision(PushVerdict.Send, newest);
    }
}
