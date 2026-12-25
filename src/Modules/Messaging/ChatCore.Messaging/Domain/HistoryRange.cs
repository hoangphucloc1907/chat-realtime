namespace ChatCore.Messaging.Domain;

/// <summary>
/// The messages a member may read: <paramref name="JoinedAtSeq"/> &lt; seq ≤ <paramref name="LastSeq"/> (BR-008, INV-13),
/// where the last one is the newest message, or the one at which the member left.
/// </summary>
internal readonly record struct ReadWindow(long JoinedAtSeq, long LastSeq);

/// <summary>
/// The seqs of one page of history. Because seq has no gaps (INV-10), the page follows from arithmetic alone: no OFFSET,
/// no extra row to see whether there is more, and a new message never shifts a page.
/// </summary>
internal readonly record struct HistoryRange
{
    private readonly ReadWindow _window;

    private HistoryRange(ReadWindow window, long first, long last) => (_window, First, Last) = (window, first, last);

    /// <summary>The first seq of the page. Of an empty page: where it would begin.</summary>
    public long First { get; }

    public long Last { get; }

    public bool IsEmpty => Last < First;

    public bool HasMoreBefore => Math.Min(First - 1, _window.LastSeq) > _window.JoinedAtSeq;

    public bool HasMoreAfter => Math.Max(Last, _window.JoinedAtSeq) < _window.LastSeq;

    public static HistoryRange After(ReadWindow window, long seq, int limit)
    {
        var first = Math.Max(seq, window.JoinedAtSeq) + 1;
        return new HistoryRange(window, first, Math.Max(Math.Min(first + limit - 1, window.LastSeq), first - 1));
    }

    public static HistoryRange Before(ReadWindow window, long seq, int limit)
    {
        var last = Math.Min(seq - 1, window.LastSeq);
        return new HistoryRange(window, Math.Min(Math.Max(last - limit + 1, window.JoinedAtSeq + 1), last + 1), last);
    }

    /// <summary>The seq in the middle, and full pages at both ends of the window.</summary>
    public static HistoryRange Around(ReadWindow window, long seq, int limit)
    {
        var first = Math.Max(seq - (limit / 2), window.JoinedAtSeq + 1);
        var last = Math.Min(first + limit - 1, window.LastSeq);
        first = Math.Max(last - limit + 1, window.JoinedAtSeq + 1);
        return new HistoryRange(window, first, Math.Max(last, first - 1));
    }
}
