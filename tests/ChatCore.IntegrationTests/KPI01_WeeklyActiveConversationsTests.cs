using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Json;
using Npgsql;
using NpgsqlTypes;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0308: KPI-01 through the consumer analytics (extensibility §4.4).</summary>
public sealed class KPI01_WeeklyActiveConversationsTests(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private const string Consumer = "analytics";
    private const string Flag = "Features:analytics.consumer";
    private static readonly TimeSpan _window = TimeSpan.FromDays(7);
    private readonly ValkeyServer _valkey = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => _valkey.InitializeAsync();

    public ValueTask DisposeAsync() => _valkey.DisposeAsync();

    [Fact]
    public async Task Conversation_counts_once_two_people_have_written_and_no_content_is_kept()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        StartWorker(system);
        var (alice, bob) = (User.Create(), User.Create());
        // Letters that no identifier and no time can contain.
        const string Secret = "bí mật xyzzy";
        var monologue = await system.System.CreateConversationAsync(alice.Id, bob.Id);
        await SendAsync(system, alice, monologue, Secret);
        await SendAsync(system, alice.OnAnotherDevice(), monologue, Secret);
        // The system message about the new group has Alice as its sender, but she has written nothing.
        var group = await CreateGroupAsync(system, alice, bob);
        await SendAsync(system, bob, group, Secret);
        await HandledAsync(system);
        Assert.Equal(0, await CountActiveAsync(system));

        await SendAsync(system, alice, group, Secret);
        await HandledAsync(system);

        Assert.Equal(1, await CountActiveAsync(system));
        var stored = string.Join('\n', await RowsAsync(system));
        Assert.Contains(group.ToString(), stored, StringComparison.Ordinal);
        Assert.DoesNotContain("xyzzy", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Number_is_right_at_any_time_whatever_the_order_and_the_repetitions_of_the_events()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var messages = CreateMessages();
        await InsertAsync(system, messages);
        // Two workers, so events of one conversation are also handled at the same time.
        StartWorker(system);
        StartWorker(system);
        await HandledAsync(system);

        await AssertCountsAsync(system, messages);
        var rows = await RowsAsync(system);

        // Copies that the framework recognises (ADR-0027).
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        var entries = await database.StreamRangeAsync(EventSystem.Stream);
        await PublishAgainAsync(database, entries);
        Assert.Equal(rows, await RowsAsync(system));

        // Copies of events that a crash left half done: handled, but not recorded. In the opposite order.
        await system.System.ExecuteAsync($"DELETE FROM platform.processed_events WHERE consumer = '{Consumer}'");
        await PublishAgainAsync(database, [.. entries.Reverse()]);
        await HandledAsync(system);
        Assert.Equal(rows, await RowsAsync(system));

        // From nothing in the opposite order gives the same as in the first one.
        await system.System.ExecuteAsync(
            $"TRUNCATE analytics.conversation_senders; DELETE FROM platform.processed_events WHERE consumer = '{Consumer}'");
        await PublishAgainAsync(database, [.. entries.Reverse()]);
        await HandledAsync(system);
        Assert.Equal(rows, await RowsAsync(system));
    }

    [Fact]
    public async Task Consumer_switched_on_later_catches_up_with_the_events_on_the_stream()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var messages = CreateMessages();
        await InsertAsync(system, messages);
        await using (var off = system.StartWorker([]))
        {
            await EventSystem.EventuallyAsync(
                async () => await system.CountAsync("platform.outbox_events WHERE published_at IS NULL") == 0,
                "all are published");
            await using var connection = await _valkey.ConnectAsync();
            Assert.DoesNotContain(
                await connection.GetDatabase().StreamGroupInfoAsync(EventSystem.Stream), group => group.Name == Consumer);
        }

        Assert.Empty(await RowsAsync(system));

        StartWorker(system);

        await HandledAsync(system);
        await AssertCountsAsync(system, messages);
    }

    private static void StartWorker(EventSystem system) => system.StartWorker([], (Flag, "true"));

    /// <summary>Few people and conversations over three weeks, so that every edge of the window is hit.</summary>
    private static List<MessageCreatedV1> CreateMessages()
    {
        var random = new Random(308);
        var conversations = Enumerable.Range(0, 8).Select(_ => TestSystem.NewId()).ToArray();
        var people = Enumerable.Range(0, 4).Select(_ => TestSystem.NewId()).ToArray();
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var end = new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        // The order of the list, in which the events are published, has nothing to do with the times.
        return [.. Enumerable.Range(1, 160).Select(seq => Message(
            random.GetItems(conversations, 1)[0],
            random.GetItems(people, 1)[0],
            end.AddMinutes(-random.Next(21 * 24 * 60)),
            random.Next(10) switch
            {
                0 => ("agent", "text"),
                1 => ("bot", "text"),
                2 => ("user", "system.member_added"),
                _ => ("user", "text"),
            },
            seq))];
    }

    private static MessageCreatedV1 Message(
        Guid conversation, Guid sender, DateTime at, (string Sender, string Message) type, long seq) => new(
            conversation,
            "group",
            seq,
            TestSystem.NewId(),
            sender,
            type.Sender,
            type.Message,
            JsonSerializer.SerializeToElement(new[] { new { type = "text", text = "x" } }),
            "x",
            [],
            ReplyToSeq: null,
            MembershipVersion: 1,
            at);

    /// <summary>The definition in success-metrics §2, calculated from the messages themselves.</summary>
    private static long Expected(IEnumerable<MessageCreatedV1> messages, DateTime at) => messages
        .Where(message => message is { SenderType: "user", Type: "text" })
        .Where(message => message.CreatedAt > at - _window && message.CreatedAt <= at)
        .GroupBy(message => message.ConversationId)
        .Count(conversation => conversation.Select(message => message.SenderId).Distinct().Count() >= 2);

    private static async Task AssertCountsAsync(EventSystem system, List<MessageCreatedV1> messages)
    {
        // The moments at which a message enters or leaves the window, and just before them.
        DateTime[] moments =
        [
            .. messages.SelectMany(message => new[] { message.CreatedAt, message.CreatedAt + _window })
                .SelectMany(moment => new[] { moment, moment.AddMicroseconds(-1) }),
        ];
        await using var connection = new NpgsqlConnection(system.System.AdminConnectionString);
        await connection.OpenAsync(Token);
        // Days are days in UTC, whatever the session says; Berlin changes its clocks, too.
        await using var command = new NpgsqlCommand(
            """
            SET TIME ZONE 'Europe/Berlin';
            SELECT analytics.weekly_active_conversations(moment)
              FROM unnest(@moments) WITH ORDINALITY AS m (moment, n) ORDER BY n
            """,
            connection);
        command.Parameters.AddWithValue("moments", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz, moments);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var counts = new List<long>();
        while (await reader.ReadAsync(Token))
        {
            counts.Add(reader.GetInt64(0));
        }

        Assert.Equal(moments.Select(moment => Expected(messages, moment)), counts);
        Assert.True(counts.Distinct().Count() > 3, "The data is too simple to prove anything");
    }

    private static async Task InsertAsync(EventSystem system, List<MessageCreatedV1> messages)
    {
        await using var connection = new NpgsqlConnection(system.System.AdminConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO platform.outbox_events (id, aggregate_type, aggregate_id, type, stream, payload, workspace_id)
            SELECT uuidv7(), 'conversation', (payload ->> 'conversation_id')::uuid, @type, @stream, payload, @workspace
              FROM unnest(@payloads) AS payload
            """,
            connection);
        command.Parameters.AddWithValue("type", EventSystem.MessageCreated);
        command.Parameters.AddWithValue("stream", EventSystem.Stream);
        command.Parameters.AddWithValue("workspace", TestSystem.WorkspaceId);
        command.Parameters.AddWithValue(
            "payloads",
            NpgsqlDbType.Array | NpgsqlDbType.Jsonb,
            messages.Select(message => JsonSerializer.Serialize(message, WireJson.Options)).ToArray());
        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task PublishAgainAsync(IDatabase database, StreamEntry[] entries)
    {
        foreach (var entry in entries)
        {
            await database.StreamAddAsync(EventSystem.Stream, entry.Values);
        }

        await EventSystem.EventuallyAsync(
            async () =>
            {
                var group = (await database.StreamGroupInfoAsync(EventSystem.Stream)).Single(info => info.Name == Consumer);
                return group is { Lag: 0, PendingMessageCount: 0 };
            },
            "the copies are acknowledged");
        Assert.False(await database.KeyExistsAsync($"events:dlq:{Consumer}"));
    }

    private static Task HandledAsync(EventSystem system) => EventSystem.EventuallyAsync(
        async () => await system.CountAsync($"""
            platform.outbox_events o
             WHERE type = '{EventSystem.MessageCreated}'
               AND NOT EXISTS (SELECT FROM platform.processed_events p WHERE p.consumer = '{Consumer}' AND p.event_id = o.id)
            """) == 0,
        "all messages are handled");

    private static async Task<long> CountActiveAsync(EventSystem system) =>
        await PostgreSqlFixture.QueryAsync<long>(
            system.System.AdminConnectionString, "SELECT analytics.weekly_active_conversations()", Token);

    private static async Task<string[]> RowsAsync(EventSystem system) =>
        await PostgreSqlFixture.QueryAsync<string[]>(
            system.System.AdminConnectionString,
            "SELECT coalesce(array_agg(s::text ORDER BY s::text), '{}') FROM analytics.conversation_senders s",
            Token) ?? [];

    private static async Task SendAsync(EventSystem system, User sender, Guid conversation, string text)
    {
        using var response = await system.System.SendAsync(sender, conversation, text);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> CreateGroupAsync(EventSystem system, User owner, User other)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/conversations/groups");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        request.Content = JsonContent.Create(new { title = "x", member_ids = new[] { other.Id } });
        using var response = await system.System.Api.Client.SendAsync(request, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("id").GetGuid();
    }
}
