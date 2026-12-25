using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Tests;

/// <summary>FR-042, BR-008: compared with a model that filters a list, for every small combination.</summary>
public sealed class HistoryRangeTests
{
    private const int MaxSeq = 9;

    [Fact]
    public void Every_page_is_what_a_filter_over_all_messages_would_return()
    {
        var checkedCases = 0;
        foreach (var (joined, last) in Windows())
        {
            var visible = Enumerable.Range(1, MaxSeq).Select(seq => (long)seq)
                .Where(seq => seq > joined && seq <= last)
                .ToArray();
            for (var limit = 1; limit <= MaxSeq + 1; limit++)
            {
                for (long position = 0; position <= MaxSeq + 2; position++)
                {
                    Check(
                        HistoryRange.After(new ReadWindow(joined, last), position, limit),
                        [.. visible.Where(seq => seq > position).Take(limit)],
                        visible);
                    Check(
                        HistoryRange.Before(new ReadWindow(joined, last), position, limit),
                        [.. visible.Where(seq => seq < position).TakeLast(limit)],
                        visible);
                    checkedCases += 2;
                }
            }
        }

        Assert.True(checkedCases > 5_000);
    }

    [Fact]
    public void Around_contains_the_position_and_is_as_full_as_the_window_allows()
    {
        foreach (var (joined, last) in Windows())
        {
            var visible = Enumerable.Range(1, MaxSeq).Select(seq => (long)seq)
                .Where(seq => seq > joined && seq <= last)
                .ToArray();
            for (var limit = 1; limit <= MaxSeq + 1; limit++)
            {
                for (long position = 0; position <= MaxSeq + 2; position++)
                {
                    var range = HistoryRange.Around(new ReadWindow(joined, last), position, limit);

                    var page = Seqs(range);
                    Assert.Equal(Math.Min(limit, visible.Length), page.Length);
                    Check(range, page, visible);
                    if (visible.Contains(position))
                    {
                        Assert.Contains(position, page);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(1, 100)]
    [InlineData(7, 3)]
    [InlineData(100, 100)]
    public void Walking_in_either_direction_visits_every_message_once(int limit, int joined)
    {
        var window = new ReadWindow(joined, 1_000);
        var forwards = new List<long>();
        for (var range = HistoryRange.After(window, 0, limit); ; range = HistoryRange.After(window, range.Last, limit))
        {
            forwards.AddRange(Seqs(range));
            if (!range.HasMoreAfter)
            {
                break;
            }
        }

        var backwards = new List<long>();
        for (var range = HistoryRange.Before(window, long.MaxValue, limit); ; range = HistoryRange.Before(window, range.First, limit))
        {
            backwards.InsertRange(0, Seqs(range));
            if (!range.HasMoreBefore)
            {
                break;
            }
        }

        var all = Enumerable.Range(joined + 1, 1_000 - joined).Select(seq => (long)seq);
        Assert.Equal(all, forwards);
        Assert.Equal(all, backwards);
    }

    private static IEnumerable<(long Joined, long Last)> Windows() =>
        from joined in Enumerable.Range(0, MaxSeq + 1)
        from last in Enumerable.Range(0, MaxSeq + 1)
        select ((long)joined, (long)last);

    private static void Check(HistoryRange range, long[] expected, long[] visible)
    {
        Assert.Equal(expected, Seqs(range));
        // For an empty page the flags still say on which side there is something.
        var (first, last) = expected.Length > 0 ? (expected[0], expected[^1]) : (range.First, range.Last);
        Assert.Equal(visible.Any(seq => seq < first), range.HasMoreBefore);
        Assert.Equal(visible.Any(seq => seq > last), range.HasMoreAfter);
    }

    private static long[] Seqs(HistoryRange range) =>
        range.IsEmpty ? [] : [.. Enumerable.Range(0, (int)(range.Last - range.First + 1)).Select(offset => range.First + offset)];
}
