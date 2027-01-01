using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ChatCore.Platform.Events;

/// <summary>
/// Deletes old entries of an event stream (ADR-0032): those that every group of the stream has confirmed after 24 hours,
/// all others after 7 days. What a group loses in this way is logged and counted.
/// </summary>
internal sealed partial class EventStreamTrimmer(
    ConsumerMetrics metrics, TimeProvider time, ILogger<EventStreamTrimmer> logger)
{
    private static readonly TimeSpan _confirmedRetention = TimeSpan.FromHours(24);
    private static readonly TimeSpan _maxRetention = TimeSpan.FromDays(7);

    // KEYS: the stream. ARGV: the times in ms before which entries go when they are confirmed, and in any case. Returns the
    // name of each group that has lost entries, followed by their number.
    //
    // One script, because nothing else runs in between. With separate commands another worker could read after the pending
    // entries were looked up and before the last delivered ID was: the entries it got would look confirmed. And of several
    // workers that trim at the same time only one deletes an entry, so only that one counts it.
    //
    // It has no flags (#!lua), because Valkey would then refuse it when its memory is full, which is when it is needed most.
    private const string Trim = """
        local function parse(id)
          local ms, seq = string.match(id, '^(%d+)-(%d+)$')
          return {tonumber(ms), tonumber(seq)}
        end
        local function is_before(a, b)
          return a[1] < b[1] or (a[1] == b[1] and a[2] < b[2])
        end
        local function delete_before(id)
          return redis.call('XTRIM', KEYS[1], 'MINID', string.format('%.0f-%.0f', id[1], id[2]))
        end

        if redis.call('EXISTS', KEYS[1]) == 0 then
          return {}
        end
        local confirmed, expired = {tonumber(ARGV[1]), 0}, {tonumber(ARGV[2]), 0}
        local groups = {}
        for _, reply in ipairs(redis.call('XINFO', 'GROUPS', KEYS[1])) do
          local info = {}
          for i = 1, #reply, 2 do
            info[reply[i]] = reply[i + 1]
          end
          -- Everything from here on was never delivered to the group; before it, all is confirmed that is not pending.
          local unread = parse(info['last-delivered-id'])
          unread[2] = unread[2] + 1
          local group = {name = info['name'], unread = unread, lost = 0}
          groups[#groups + 1] = group
          if is_before(unread, confirmed) then
            confirmed = unread
          end
          local pending = redis.call('XPENDING', KEYS[1], group.name)
          if pending[1] > 0 then
            local oldest = parse(pending[2])
            if is_before(oldest, confirmed) then
              confirmed = oldest
            end
            if is_before(oldest, expired) then
              local start = '-'
              repeat
                local page = redis.call('XPENDING', KEYS[1], group.name, start, '(' .. ARGV[2] .. '-0', 1000)
                for _, entry in ipairs(page) do
                  -- An entry that is gone stays pending. It was counted when it was deleted.
                  group.lost = group.lost + #redis.call('XRANGE', KEYS[1], entry[1], entry[1])
                end
                start = #page > 0 and '(' .. page[#page][1]
              until #page < 1000
            end
          end
        end

        -- Deletes what has expired in steps, from one group's first unread entry to the next one's. The number of each
        -- step is what the groups before it have not read, and no content has to be loaded to count it.
        table.sort(groups, function(a, b) return is_before(a.unread, b.unread) end)
        for i = 1, #groups + 1 do
          local from = groups[i] and is_before(groups[i].unread, expired) and groups[i].unread or expired
          local deleted = delete_before(from)
          for j = 1, i - 1 do
            if is_before(groups[j].unread, expired) then
              groups[j].lost = groups[j].lost + deleted
            end
          end
        end
        if is_before(expired, confirmed) then
          delete_before(confirmed)
        end

        local result = {}
        for _, group in ipairs(groups) do
          if group.lost > 0 then
            result[#result + 1] = group.name
            result[#result + 1] = group.lost
          end
        end
        return result
        """;

    /// <summary>Safe to run in any number of processes.</summary>
    public async Task TrimAsync(IDatabase database, string stream)
    {
        var now = time.GetUtcNow();
        var lost = (RedisValue[])(await database.ScriptEvaluateAsync(
            Trim,
            [stream],
            [(now - _confirmedRetention).ToUnixTimeMilliseconds(), (now - _maxRetention).ToUnixTimeMilliseconds()]))!;
        foreach (var group in lost.Chunk(2))
        {
            var (name, events) = ((string)group[0]!, (long)group[1]);
            metrics.CountLost(stream, name, events);
            LogLost(logger, name, events, stream);
        }
    }

    [LoggerMessage(
        LogLevel.Error,
        "Consumer {Consumer} lost {LostEvents} event(s) of {EventStream}: deleted after 7 days without its confirmation")]
    private static partial void LogLost(ILogger logger, string consumer, long lostEvents, string eventStream);
}
