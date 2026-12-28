using System.Diagnostics;
using System.Net;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using StackExchange.Redis;
using static ChatCore.IntegrationTests.Receipts;

namespace ChatCore.IntegrationTests;

/// <summary>
/// INV-18: the read pointers only increase, whatever happens at the same time and whatever fails. Each test has servers of
/// its own, because all workers of a Valkey server share the reports.
/// </summary>
public sealed class INV18_ReceiptTests(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private readonly ValkeyServer _valkey = new();
    private TestSystem _system = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _valkey.InitializeAsync();
        _system = new TestSystem(postgreSql, _valkey);
        await _system.InitializeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _system.DisposeAsync();
        await _valkey.DisposeAsync();
    }

    [Fact]
    public async Task Pointers_only_increase_while_two_workers_apply_reports_in_any_order_and_people_write()
    {
        const int Last = 40;
        var people = Enumerable.Range(0, 12).Select(_ => User.Create()).ToArray();
        var groups = new List<Guid>();
        for (var number = 0; number < 5; number++)
        {
            groups.Add(await _system.CreateConversationAsync([.. people.Select(person => person.Id)]));
            await _system.FillAsync(groups[^1], people[0], Last);
        }

        // Whatever writes the row, now and in between.
        await _system.ExecuteAsync("""
            CREATE TABLE public.decreased (id uuid);
            CREATE FUNCTION public.watch() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$ BEGIN
              IF new.last_read_seq < old.last_read_seq OR new.last_delivered_seq < old.last_delivered_seq THEN
                INSERT INTO public.decreased VALUES (new.user_id);
              END IF;
              RETURN new;
            END $$;
            CREATE TRIGGER watch AFTER UPDATE ON messaging.conversation_members FOR EACH ROW EXECUTE FUNCTION public.watch()
            """);
        _system.Start("worker", ("Receipts:BatchSize", "7"), ("Receipts:BatchWindowMs", "0"));
        _system.Start("worker", ("Receipts:BatchSize", "7"), ("Receipts:BatchWindowMs", "0"));
        var random = new Random(501);
        var reports = (
            from person in people[1..]
            from @group in groups
            from seq in Enumerable.Range(1, Last)
            select new ReceiptCommand(
                person.Id,
                person.DeviceId,
                @group,
                seq % 3 == 0 ? null : seq,
                seq % 3 == 1 ? null : seq,
                TimeProvider.System.GetUtcNow())).ToArray();
        random.Shuffle(reports);
        var stream = _system.Api.Services.GetRequiredService<IReceiptCommands>();

        var reporting = Parallel.ForEachAsync(
            reports.Chunk(10),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = Token },
            async (chunk, cancellationToken) => Assert.True(await stream.TryAddAsync(chunk, cancellationToken)));
        // Sending moves the pointers of the sender in the row that the workers write, too.
        var sending = Parallel.ForEachAsync(
            Enumerable.Range(0, 60),
            new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = Token },
            async (number, _) =>
            {
                using var sent = await _system.SendAsync(people[1 + (number % 11)], groups[number % 5], "x");
                Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
            });
        await Task.WhenAll(reporting, sending);
        await StreamIsEmptyAsync();

        Assert.Equal(0, await _system.CountAsync("public.decreased"));
        Assert.Equal(0, await _system.CountAsync("""
            messaging.conversation_members m JOIN messaging.conversations c ON c.id = m.conversation_id
             WHERE m.last_read_seq > m.last_delivered_seq OR m.last_delivered_seq > c.last_seq
            """));
        // Everybody has reported 40 as delivered (40 % 3 = 1) and 39 as read, and what they have written themselves counts too.
        Assert.Equal(0, await _system.CountAsync($"""
            messaging.conversation_members m
             CROSS JOIN LATERAL (SELECT coalesce(max(seq), 0) AS own FROM messaging.messages s
                                  WHERE s.conversation_id = m.conversation_id AND s.sender_id = m.user_id) written
             WHERE m.user_id <> '{people[0].Id}'
               AND (m.last_read_seq <> greatest(39, own) OR m.last_delivered_seq <> greatest(40, own))
            """));
    }

    [Fact]
    public async Task Pointers_that_were_stored_but_not_told_are_told_after_all()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await _system.CreateConversationAsync(alice.Id, bob.Id);
        await _system.FillAsync(conversation, alice, 3);
        await using var ofAlice = await RealtimeClient.ConnectAsync(_system.Gateway1, alice, Capability);
        await using var laptop = await RealtimeClient.ConnectAsync(_system.Gateway1, bob);
        await using var phone = await RealtimeClient.ConnectAsync(_system.Gateway1, bob.OnAnotherDevice());
        // Fails after the pointers are stored, as when Valkey goes away at that moment.
        _system.Start("worker", services => services.Replace(ServiceDescriptor.Singleton<IRealtimeFanout>(provider =>
            new FailingFanout(ActivatorUtilities.CreateInstance<Messaging.Infrastructure.ValkeyRealtimeFanout>(provider)))));

        await laptop.ReadAsync(conversation, 3);

        Assert.Equal(Receipt(conversation, bob, "3/3"), await ofAlice.NextAsync());
        Assert.Equal(Marker(conversation, "3/3"), await phone.NextAsync());
        await StreamIsEmptyAsync();
    }

    [Fact]
    public async Task Reports_of_a_worker_that_is_gone_are_taken_over()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await _system.CreateConversationAsync(alice.Id, bob.Id);
        await _system.FillAsync(conversation, alice, 3);
        using var accepted = await _system.ReportAsync(bob, conversation, new { read_seq = 2 });
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        await using var valkey = await _valkey.ConnectAsync();
        var database = valkey.GetDatabase();
        // It has read the report a minute ago, and nothing since.
        await database.StreamCreateConsumerGroupAsync(ReceiptCommands.Stream, "receipts", "0-0");
        var taken = Assert.Single(await database.StreamReadGroupAsync(ReceiptCommands.Stream, "receipts", "gone", ">"));
        await database.ExecuteAsync(
            "XCLAIM", ReceiptCommands.Stream, "receipts", "gone", "0", taken.Id.ToString(), "IDLE", "60000");

        _system.Start("worker");

        await _system.PointersBecomeAsync(conversation, bob, "2/2");
        await StreamIsEmptyAsync();
    }

    [Fact]
    public async Task Device_whose_report_comes_again_together_with_a_stored_one_is_told_about_that()
    {
        var (alice, laptop) = (User.Create(), User.Create());
        var phone = laptop.OnAnotherDevice();
        var conversation = await _system.CreateConversationAsync(alice.Id, laptop.Id);
        await _system.FillAsync(conversation, alice, 8);
        await using var onLaptop = await RealtimeClient.ConnectAsync(_system.Gateway1, laptop);
        // One worker has stored what the phone has read and died before it told anybody, another one died with the report of
        // the laptop. Both reports come to the next worker at once.
        await _system.ExecuteAsync(
            $"UPDATE messaging.conversation_members SET last_read_seq = 5, last_delivered_seq = 5 WHERE conversation_id = '{conversation}' AND user_id = '{laptop.Id}'");
        using var read = await _system.ReportAsync(phone, conversation, new { read_seq = 5 });
        using var delivered = await _system.ReportAsync(laptop, conversation, new { delivered_seq = 8 });
        await using var valkey = await _valkey.ConnectAsync();
        var database = valkey.GetDatabase();
        await database.StreamCreateConsumerGroupAsync(ReceiptCommands.Stream, "receipts", "0-0");
        foreach (var entry in await database.StreamReadGroupAsync(ReceiptCommands.Stream, "receipts", "gone", ">"))
        {
            await database.ExecuteAsync(
                "XCLAIM", ReceiptCommands.Stream, "receipts", "gone", "0", entry.Id.ToString(), "IDLE", "60000");
        }

        _system.Start("worker");

        Assert.Equal(Marker(conversation, "8/5"), await onLaptop.NextAsync());
    }

    [Fact]
    public async Task Worker_goes_on_after_Valkey_has_lost_everything_and_after_an_entry_it_cannot_read()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await _system.CreateConversationAsync(alice.Id, bob.Id);
        await _system.FillAsync(conversation, alice, 3);
        _system.Start("worker");
        using var first = await _system.ReportAsync(bob, conversation, new { read_seq = 1 });
        await _system.PointersBecomeAsync(conversation, bob, "1/1");
        await using var valkey = await _valkey.ConnectAsync();

        await valkey.GetDatabase().ExecuteAsync("FLUSHALL"); // FM-23: the group is gone, too.
        await valkey.GetDatabase().StreamAddAsync(ReceiptCommands.Stream, "user_id", "nobody");
        using var second = await _system.ReportAsync(bob, conversation, new { read_seq = 3 });

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        await _system.PointersBecomeAsync(conversation, bob, "3/3");
        await StreamIsEmptyAsync();
    }

    [Fact]
    public async Task Without_Valkey_the_request_can_be_repeated()
    {
        var bob = User.Create();
        var conversation = await _system.CreateConversationAsync(bob.Id);
        await _valkey.StopAsync();

        using var response = await _system.ReportAsync(bob, conversation, new { read_seq = 0 });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("receipts.unavailable", await response.CodeAsync());
    }

    [Fact]
    public async Task Batch_gives_way_when_a_row_is_locked_for_long_and_comes_again()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await _system.CreateConversationAsync(alice.Id, bob.Id);
        await _system.FillAsync(conversation, alice, 3);
        await using var worker = _system.Start("worker");
        var store = worker.Services.GetRequiredService<IReceiptStore>();
        await using var other = new NpgsqlConnection(_system.AdminConnectionString);
        await other.OpenAsync(Token);
        await using var transaction = await other.BeginTransactionAsync(Token);
        await using (var command = new NpgsqlCommand(
            $"SELECT FROM messaging.conversation_members WHERE conversation_id = '{conversation}' FOR UPDATE", other, transaction))
        {
            await command.ExecuteNonQueryAsync(Token);
        }

        var watch = Stopwatch.StartNew();
        var refused = await Assert.ThrowsAsync<PostgresException>(() => store.AdvanceAsync(
            [new MergedReceipt(conversation, bob.Id, 2, null, 2, null)], includeUnchanged: false, Token));

        // Before PostgreSQL looks for a deadlock (1 s) and could end the transaction of somebody else.
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, refused.SqlState);
        Assert.InRange(watch.Elapsed.TotalMilliseconds, 400, 950);
        using var accepted = await _system.ReportAsync(bob, conversation, new { read_seq = 3 });
        await Task.Delay(1_200, Token);
        Assert.Equal("0/0", await _system.PointersAsync(conversation, bob));
        await transaction.RollbackAsync(Token);
        await _system.PointersBecomeAsync(conversation, bob, "3/3");
        // The limit was only for that transaction, not for the next user of the connection.
        await using var again = worker.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand("SHOW lock_timeout");
        Assert.NotEqual("500ms", await again.ExecuteScalarAsync(Token));
    }

    [Fact]
    public async Task Entry_is_as_in_the_contract_and_many_reports_become_one_write()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await _system.CreateConversationAsync(alice.Id, bob.Id);
        await _system.FillAsync(conversation, alice, 30);
        await using var laptop = await RealtimeClient.ConnectAsync(_system.Gateway1, bob);
        await using var phone = await RealtimeClient.ConnectAsync(_system.Gateway1, bob.OnAnotherDevice());
        for (var seq = 1; seq <= 15; seq++)
        {
            await laptop.DeliveredAsync(seq + 15, conversation);
            await laptop.ReadAsync(conversation, seq);
        }

        using var overRest = await _system.ReportAsync(bob, conversation, new { delivered_seq = 1, read_seq = 1 });
        await laptop.DrainAsync();
        await using var valkey = await _valkey.ConnectAsync();
        var entries = await valkey.GetDatabase().StreamRangeAsync(ReceiptCommands.Stream);
        Assert.Equal(31, entries.Length);
        Assert.All(entries, entry => Assert.Empty(Contract.Current.FindInReceiptCommand(
            entry.Values.ToDictionary(field => field.Name.ToString(), field => field.Value.ToString()))));

        _system.Start("worker");

        Assert.Equal(Marker(conversation, "30/15"), await phone.NextAsync());
        await StreamIsEmptyAsync();
        Assert.Empty(await phone.DrainAsync());
    }

    /// <summary>
    /// QS-019: p95 ≤ 2 s. 100 people with 2 devices on two gateways, while messages are sent. In one process with everything
    /// else, so it shows that the mechanism is fast enough, not what the demo host reaches (PERF-QS019).
    /// </summary>
    [Fact]
    public async Task Second_device_of_100_people_is_told_within_2_seconds()
    {
        const int Rounds = 5;
        _system.Start("worker");
        // Now, not when the first of 200 clients asks for them at the same time.
        var (gateway1, gateway2) = (_system.Gateway1, _system.Gateway2);
        var alice = User.Create();
        var people = Enumerable.Range(0, 100).Select(_ => User.Create()).ToArray();
        var conversations = new List<Guid>();
        foreach (var person in people)
        {
            conversations.Add(await _system.CreateConversationAsync(alice.Id, person.Id));
            await _system.FillAsync(conversations[^1], alice, Rounds);
        }

        var busy = await _system.CreateConversationAsync(alice.Id);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var load = Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    using var sent = await _system.SendAsync(alice, busy, "x");
                    await Task.Delay(20, Token);
                }
            },
            Token);

        var times = await Task.WhenAll(people.Select(async (person, index) =>
        {
            await using var laptop = await RealtimeClient.ConnectAsync(gateway1, person);
            await using var phone = await RealtimeClient.ConnectAsync(gateway2, person.OnAnotherDevice());
            var measured = new List<double>();
            for (var seq = 1; seq <= Rounds; seq++)
            {
                // Spread over the window in which the worker collects.
                await Task.Delay(100 + (index * 7 % 200), Token);
                var watch = Stopwatch.StartNew();
                await laptop.ReadAsync(conversations[index], seq);
                Assert.Equal(Marker(conversations[index], $"{seq}/{seq}"), await phone.NextAsync());
                measured.Add(watch.Elapsed.TotalSeconds);
            }

            return measured;
        }));
        await stop.CancelAsync();
        await load;

        var sorted = times.SelectMany(measured => measured).Order().ToArray();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{sorted.Length} reads: p50 {sorted[sorted.Length / 2]:F3} s, p95 {sorted[sorted.Length * 95 / 100]:F3} s, max {sorted[^1]:F3} s");
        Assert.InRange(sorted[sorted.Length * 95 / 100], 0, 2);
    }

    /// <summary>A worker deletes what it has applied.</summary>
    private async Task StreamIsEmptyAsync()
    {
        await using var valkey = await _valkey.ConnectAsync();
        for (var attempt = 0; await valkey.GetDatabase().StreamLengthAsync(ReceiptCommands.Stream) > 0; attempt++)
        {
            Assert.True(attempt < 750, "The reports were not applied in 15 s.");
            await Task.Delay(20, Token);
        }

        Assert.Equal(0, (await valkey.GetDatabase().StreamPendingAsync(ReceiptCommands.Stream, "receipts")).PendingMessageCount);
    }

    private sealed class FailingFanout(IRealtimeFanout inner) : IRealtimeFanout
    {
        private int _calls;

        public Task PublishAsync(
            IReadOnlyCollection<Delivery> deliveries, DateTimeOffset receivedAt, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref _calls) == 1
                ? throw new InvalidOperationException("Valkey went away at this moment")
                : inner.PublishAsync(deliveries, receivedAt, cancellationToken);

        public Task MarkDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
            inner.MarkDeliveredAsync(conversationId, seq, cancellationToken);

        public Task<bool> IsDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
            inner.IsDeliveredAsync(conversationId, seq, cancellationToken);
    }
}
