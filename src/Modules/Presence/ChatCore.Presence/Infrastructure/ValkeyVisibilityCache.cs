using System.Globalization;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Domain;
using StackExchange.Redis;

namespace ChatCore.Presence.Infrastructure;

/// <summary>The keys are in data-model §4.</summary>
internal sealed class ValkeyVisibilityCache(IConnectionMultiplexer valkey) : IVisibilityCache
{
    private const string Questions = "presence:asked";
    private const string ViewerPrefix = "viewer:";
    private const string PersonPrefix = "person:";
    private const int BatchSize = 100;

    // Keeps the set of somebody who may see nobody, because Valkey has no empty sets.
    private const string Nobody = "-";
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(10);

    // Longer than any answer takes to look up.
    private static readonly TimeSpan _versionLifetime = TimeSpan.FromHours(1);

    // "h" is the answer for every reason. "?" only for people whom the viewer shares a conversation with.
    private const string Read = """
        local viewer = ARGV[1]
        local hides = redis.call('GET', 'presence:hidden:' .. viewer)
        local shares = 'user:shares:' .. viewer
        if not hides or (hides == '0' and redis.call('EXISTS', shares) == 0) then
          return {}
        end
        local answers = {}
        for i = 2, #ARGV do
          local person = ARGV[i]
          if hides ~= '0' or redis.call('SISMEMBER', shares, person) == 0 then
            answers[i - 1] = 'h'
          else
            local hidden = redis.call('GET', 'presence:hidden:' .. person)
            local state = redis.call('HMGET', 'presence:state:' .. person, 'status', 'last')
            if hidden and hidden ~= '0' then
              answers[i - 1] = 'h'
            elseif not hidden or not state[1] then
              answers[i - 1] = '?'
            elseif state[1] == 'online' then
              answers[i - 1] = 'on'
            else
              answers[i - 1] = state[2] or ''
            end
          end
        end
        return answers
        """;

    private const string StoreLastSeen = """
        local key, at = 'presence:state:' .. ARGV[1], tonumber(ARGV[2])
        if redis.call('HSETNX', key, 'status', 'offline') == 1 then
          redis.call('PEXPIRE', key, ARGV[3])
        end
        if at and at > tonumber(redis.call('HGET', key, 'last') or 0) and redis.call('HGET', key, 'status') ~= 'online' then
          redis.call('HSET', key, 'last', at)
        end
        if at and ARGV[4] == '1' and at > tonumber(redis.call('HGET', key, 'seen') or 0) then
          redis.call('HSET', key, 'seen', at)
        end
        if at and ARGV[4] == '1' and at > tonumber(redis.call('HGET', 'presence:unsaved', ARGV[1]) or 0) then
          redis.call('HSET', 'presence:unsaved', ARGV[1], at)
        end
        """;

    public async Task<View> ReadAsync(Guid viewerId, IReadOnlyList<Guid> people)
    {
        var answers = (string[])(await valkey.GetDatabase().ScriptEvaluateAsync(
            Read, values: [viewerId.ToString(), .. people.Select(person => (RedisValue)person.ToString())]))!;
        return answers.Length == 0
            ? new View(people.Count == 0, [.. people.Select(_ => (PersonStatus?)null)])
            : new View(true, [.. people.Zip(answers, ToStatus)]);
    }

    public Task AskAsync(IReadOnlyCollection<Question> questions) =>
        valkey.GetDatabase().SetAddAsync(
            Questions,
            [.. questions.Select(question =>
                (RedisValue)$"{(question.IsViewer ? ViewerPrefix : PersonPrefix)}{question.UserId}")]);

    public async Task<IReadOnlyCollection<Question>> TakeQuestionsAsync() =>
        [.. (await valkey.GetDatabase().SetPopAsync(Questions, BatchSize)).Select(item => item.ToString()).Select(item =>
            new Question(
                Guid.Parse(item.AsSpan(item.IndexOf(':', StringComparison.Ordinal) + 1)),
                item.StartsWith(ViewerPrefix, StringComparison.Ordinal)))];

    public async Task ForgetAsync(IReadOnlyCollection<Guid> userIds, bool withHiding)
    {
        var database = valkey.GetDatabase();
        await Task.WhenAll(userIds.Select(user =>
        {
            // The version first: whoever has looked something up before cannot store it after the deletion.
            var change = database.CreateTransaction();
            _ = change.StringIncrementAsync(Version(user));
            _ = change.KeyExpireAsync(Version(user), _versionLifetime);
            _ = change.KeyDeleteAsync(withHiding ? [Shares(user), Hidden(user)] : [Shares(user)]);
            return change.ExecuteAsync();
        }));
        await TellAsync(database, userIds, withHiding);
    }

    public async Task<string?> ReadVersionAsync(Guid userId) =>
        await valkey.GetDatabase().StringGetAsync(Version(userId));

    public async Task<bool> TryStoreAsync(
        Guid userId, string? version, bool isHiding, IReadOnlyCollection<Guid>? visible)
    {
        var database = valkey.GetDatabase();
        var change = database.CreateTransaction();
        change.AddCondition(Condition.StringEqual(Version(userId), version));
        _ = change.StringSetAsync(Hidden(userId), isHiding ? "1" : "0", _lifetime);
        if (isHiding)
        {
            _ = change.HashSetAsync(State(userId), "hides", 1);
            _ = change.HashDeleteAsync(State(userId), "last");
            _ = change.KeyExpireAsync(State(userId), ValkeyPresenceStore.StateLifetime);
        }
        else
        {
            _ = change.HashDeleteAsync(State(userId), "hides");
        }

        if (visible is not null)
        {
            _ = change.KeyDeleteAsync(Shares(userId));
            _ = change.SetAddAsync(
                Shares(userId), [Nobody, .. visible.Select(person => (RedisValue)person.ToString())]);
            _ = change.KeyExpireAsync(Shares(userId), _lifetime);
        }

        if (!await change.ExecuteAsync())
        {
            return false;
        }

        await TellAsync(database, [userId], isAboutThem: true);
        return true;
    }

    public Task StoreLastSeenAsync(Guid userId, DateTimeOffset? at, bool isUnsaved) =>
        valkey.GetDatabase().ScriptEvaluateAsync(
            StoreLastSeen,
            values:
            [
                userId.ToString(),
                at?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) ?? "",
                (long)ValkeyPresenceStore.StateLifetime.TotalMilliseconds,
                isUnsaved ? 1 : 0,
            ]);

    private static async Task TellAsync(IDatabase database, IReadOnlyCollection<Guid> userIds, bool isAboutThem)
    {
        await database.PublishAsync(RedisChannel.Literal(PresenceChannels.Rights), string.Join(',', userIds));
        if (isAboutThem)
        {
            await Task.WhenAll(userIds.Select(user =>
                database.PublishAsync(RedisChannel.Literal(PresenceChannels.Of(user)), "")));
        }
    }

    private static PersonStatus? ToStatus(Guid person, string answer) => answer switch
    {
        "?" => null,
        "h" => PresenceStatuses.Hidden(person),
        "on" => new PersonStatus(person, PresenceStatuses.Online, null),
        "" => new PersonStatus(person, PresenceStatuses.Offline, null),
        _ => new PersonStatus(
            person,
            PresenceStatuses.Offline,
            DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(answer, CultureInfo.InvariantCulture))),
    };

    private static string Hidden(Guid user) => $"presence:hidden:{user}";

    private static string State(Guid user) => $"presence:state:{user}";

    private static string Shares(Guid user) => $"user:shares:{user}";

    private static string Version(Guid user) => $"presence:acl-version:{user}";
}
