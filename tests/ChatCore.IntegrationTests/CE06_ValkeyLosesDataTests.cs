using System.Collections.Concurrent;
using System.Net;
using ChatCore.Platform.Outbox;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>CE-06 (FM-23): Valkey is killed under load; after RB-06 every consumer has every event.</summary>
public sealed class CE06_ValkeyLosesDataTests(PostgreSqlFixture postgreSql)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_consumer_receives_every_event_after_a_kill_and_a_replay(bool volumeLost)
    {
        await using var valkey = new ValkeyServer();
        await valkey.InitializeAsync();
        await using var system = await EventSystem.StartAsync(postgreSql, valkey);
        var worker = system.StartWorker(["search", "push"]);
        var senders = Enumerable.Range(0, 8).Select(_ => User.Create()).ToArray();
        var conversation = await system.System.CreateConversationAsync([.. senders.Select(sender => sender.Id)]);
        var acknowledged = new ConcurrentBag<Guid>();
        using var load = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var sending = senders.Select(sender => SendUntilStoppedAsync(sender)).ToArray();

        await Task.Delay(1_500, TestContext.Current.CancellationToken);
        // On a busy computer that is not long enough for a real load.
        await EventSystem.EventuallyAsync(() => Task.FromResult(acknowledged.Count > 100), "there is a load");
        var killedAt = TimeProvider.System.GetUtcNow();
        await valkey.KillAsync();
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        await (volumeLost ? valkey.StartEmptyAsync() : valkey.StartAgainAsync());
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        await load.CancelAsync();
        await Task.WhenAll(sending);

        // RB-06: from the time of the kill minus 5 minutes.
        await worker.Services.GetRequiredService<OutboxReplay>().RunAsync(
            killedAt.AddMinutes(-5), TimeProvider.System.GetUtcNow().AddMinutes(1), TestContext.Current.CancellationToken);

        var stored = await system.CountAsync("messaging.messages");
        Assert.Equal(stored, await system.CountAsync("platform.outbox_events"));
        // 0 acknowledged messages lost.
        Assert.Equal(acknowledged.Count, await system.CountAsync(
            $"messaging.messages WHERE id = ANY('{{{string.Join(',', acknowledged)}}}')"));
        foreach (var consumer in (string[])["search", "push"])
        {
            await EventSystem.EventuallyAsync(
                async () => await system.CountAsync($"""
                    platform.outbox_events o WHERE NOT EXISTS (
                      SELECT FROM platform.processed_events p WHERE p.consumer = '{consumer}' AND p.event_id = o.id)
                    """) == 0,
                $"{consumer} has processed every event");
        }

        async Task SendUntilStoppedAsync(User sender)
        {
            while (!load.IsCancellationRequested)
            {
                using var response = await system.System.SendAsync(sender, conversation, "load");
                Assert.Equal(HttpStatusCode.Created, response.StatusCode); // NFR-015: Valkey is not needed to send.
                acknowledged.Add((await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("id").GetGuid());
            }
        }
    }
}
