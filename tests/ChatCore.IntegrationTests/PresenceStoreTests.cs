using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Infrastructure;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>The contract of the port PresenceStore (extensibility §1), with a clock that the test moves.</summary>
public abstract class PresenceStoreContract
{
    private readonly DateTimeOffset _start = TimeProvider.System.GetUtcNow();
    private readonly Guid _user = Cluster.NewId();

    private protected abstract IPresenceStore Store { get; }

    /// <summary>What others are told: <c>online</c>, <c>offline</c>, or null before the first change.</summary>
    private protected abstract Task<string?> StatusAsync(Guid user);

    private DateTimeOffset At(double seconds) => _start.AddSeconds(seconds);

    private async Task<string?> StatusAtAsync(double seconds)
    {
        while (!(await Store.SettleDueAsync(At(seconds))).IsComplete)
        {
        }

        return await StatusAsync(_user);
    }

    [Fact]
    public async Task First_connection_brings_a_person_online_at_once()
    {
        Assert.True(await Store.SeeAsync(_user, Cluster.NewId(), At(0)));

        Assert.Equal("online", await StatusAsync(_user));
        Assert.False(await Store.SeeAsync(_user, Cluster.NewId(), At(1)));
    }

    [Fact]
    public async Task Connection_without_a_sign_of_life_ends_after_60_seconds_whoever_looks()
    {
        await Store.SeeAsync(_user, Cluster.NewId(), At(0));

        Assert.Equal("online", await StatusAtAsync(59.9));
        Assert.Equal("offline", await StatusAtAsync(60));
    }

    [Fact]
    public async Task Every_sign_of_life_extends_the_connection()
    {
        var connection = Cluster.NewId();
        for (var at = 0; at <= 200; at += 25)
        {
            await Store.SeeAsync(_user, connection, At(at));
            Assert.Equal("online", await StatusAtAsync(at + 24));
        }

        Assert.Equal("online", await StatusAtAsync(259));
        Assert.Equal("offline", await StatusAtAsync(260));
    }

    [Fact]
    public async Task Closed_connection_counts_for_5_seconds_more()
    {
        var connection = Cluster.NewId();
        await Store.SeeAsync(_user, connection, At(0));
        await Store.CloseAsync(_user, connection, At(20));

        Assert.Equal("online", await StatusAtAsync(24.9));
        Assert.Equal("offline", await StatusAtAsync(25));
    }

    [Fact]
    public async Task Page_that_reloads_changes_nothing()
    {
        var before = Cluster.NewId();
        await Store.SeeAsync(_user, before, At(0));
        await Store.CloseAsync(_user, before, At(20));

        Assert.False(await Store.SeeAsync(_user, Cluster.NewId(), At(23)));

        for (var at = 23; at < 83; at++)
        {
            Assert.Equal("online", await StatusAtAsync(at));
        }
    }

    [Fact]
    public async Task Person_with_a_second_device_stays_online()
    {
        var (phone, laptop) = (Cluster.NewId(), Cluster.NewId());
        await Store.SeeAsync(_user, phone, At(0));
        await Store.SeeAsync(_user, laptop, At(1));
        await Store.CloseAsync(_user, phone, At(20));

        Assert.Equal("online", await StatusAtAsync(40));
        await Store.CloseAsync(_user, laptop, At(40));
        Assert.Equal("offline", await StatusAtAsync(45));
    }

    [Fact]
    public async Task Two_devices_that_close_at_the_same_moment_leave_nobody_online()
    {
        for (var round = 0; round < 50; round++)
        {
            var (user, phone, laptop) = (Cluster.NewId(), Cluster.NewId(), Cluster.NewId());
            await Task.WhenAll(Store.SeeAsync(user, phone, At(0)), Store.SeeAsync(user, laptop, At(0)));

            await Task.WhenAll(
                Store.CloseAsync(user, phone, At(20)), Store.CloseAsync(user, laptop, At(20)));

            await StatusAtAsync(25);
            Assert.Equal("offline", await StatusAsync(user));
        }
    }

    [Fact]
    public async Task Changes_are_10_seconds_apart_and_the_last_state_wins()
    {
        var changes = new List<(double At, string? Status)>();
        var status = await StatusAsync(_user);

        // Comes for 1 s every 7 s: more than the grace, so every visit would be two changes.
        for (var tenths = 0; tenths < 700; tenths++)
        {
            var (at, connection) = (tenths / 10.0, new Guid(tenths / 70, 0, 0, new byte[8]));
            if (tenths % 70 == 0)
            {
                await Store.SeeAsync(_user, connection, At(at));
            }
            else if (tenths % 70 == 10)
            {
                await Store.CloseAsync(_user, connection, At(at));
            }

            if (await StatusAtAsync(at) is { } now && now != status)
            {
                changes.Add((at, status = now));
            }
        }

        Assert.True(changes.Count >= 4, $"{changes.Count} changes");
        Assert.All(changes.Zip(changes.Skip(1)), pair => Assert.True(pair.Second.At - pair.First.At >= 10));
        Assert.Equal("offline", await StatusAtAsync(90));
    }

    [Fact]
    public async Task Change_that_had_to_wait_is_dropped_when_the_person_is_back()
    {
        var first = Cluster.NewId();
        await Store.SeeAsync(_user, first, At(0));
        await Store.CloseAsync(_user, first, At(1));
        Assert.Equal("online", await StatusAtAsync(6)); // Offline since then, but others were told something at 0.
        await Store.SeeAsync(_user, Cluster.NewId(), At(8));

        Assert.Equal("online", await StatusAtAsync(10));
        Assert.Equal("online", await StatusAtAsync(30));
    }

    [Fact]
    public async Task Waiting_change_is_due_exactly_when_it_may_be_told()
    {
        var connection = Cluster.NewId();
        await Store.SeeAsync(_user, connection, At(0));
        await Store.CloseAsync(_user, connection, At(0.1));

        Assert.Equal(At(5.1).ToUnixTimeMilliseconds(), (await Store.SettleDueAsync(At(1))).NextAt?.ToUnixTimeMilliseconds());
        Assert.Equal(At(10).ToUnixTimeMilliseconds(), (await Store.SettleDueAsync(At(6))).NextAt?.ToUnixTimeMilliseconds());
        Assert.Equal(1, (await Store.SettleDueAsync(At(10))).Changes);
        Assert.Null((await Store.SettleDueAsync(At(10))).NextAt);
    }

    [Fact]
    public async Task Several_gateways_that_look_at_the_same_time_announce_a_change_once()
    {
        for (var round = 0; round < 20; round++)
        {
            await Store.SeeAsync(Cluster.NewId(), Cluster.NewId(), At(0));
        }

        var sweeps = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Store.SettleDueAsync(At(60))));

        Assert.Equal(20, sweeps.Sum(sweep => sweep.Changes));
    }

    [Fact]
    public async Task More_people_than_one_step_takes_are_settled_in_several()
    {
        await Task.WhenAll(Enumerable.Range(0, 250).Select(_ => Store.SeeAsync(Cluster.NewId(), Cluster.NewId(), At(0))));

        var sweeps = new List<Sweep>();
        do
        {
            sweeps.Add(await Store.SettleDueAsync(At(60)));
        }
        while (!sweeps[^1].IsComplete);

        Assert.Equal(250, sweeps.Sum(sweep => sweep.Changes));
        Assert.True(sweeps.Count > 1);
    }

    [Fact]
    public async Task Connection_that_was_never_seen_can_close()
    {
        await Store.CloseAsync(_user, Cluster.NewId(), At(0));

        Assert.Null(await StatusAtAsync(100));
    }

    [Fact]
    public async Task Last_seen_is_noted_once_in_5_minutes_and_with_the_last_sign_of_life_when_offline()
    {
        var connection = Cluster.NewId();
        var noted = new List<double>();
        for (var at = 0; at <= 625; at += 25)
        {
            await Store.SeeAsync(_user, connection, At(at));
            await NoteAsync();
        }

        await StatusAtAsync(700); // The connection broke after the last ping.
        await NoteAsync();

        Assert.Equal([0, 300, 600, 625], noted);

        async Task NoteAsync()
        {
            var unsaved = await Store.ReadUnsavedAsync(500);
            if (unsaved.TryGetValue(_user, out var seen))
            {
                noted.Add(Math.Round((seen - _start).TotalSeconds));
                await Store.RemoveUnsavedAsync(unsaved);
            }
        }
    }

    [Fact]
    public async Task Note_that_changed_while_it_was_stored_stays()
    {
        var connection = Cluster.NewId();
        await Store.SeeAsync(_user, connection, At(0));
        var stored = await Store.ReadUnsavedAsync(500);
        await Store.CloseAsync(_user, connection, At(20));
        await StatusAtAsync(25);

        await Store.RemoveUnsavedAsync(stored);

        var left = await Store.ReadUnsavedAsync(500);
        Assert.Equal(At(20).ToUnixTimeMilliseconds(), left[_user].ToUnixTimeMilliseconds());
    }
}

public sealed class ValkeyPresenceStoreTests(ValkeyPresenceStoreTests.Server server)
    : PresenceStoreContract, IClassFixture<ValkeyPresenceStoreTests.Server>, IAsyncLifetime
{
    private ConnectionMultiplexer _valkey = null!;

    private protected override IPresenceStore Store => new ValkeyPresenceStore(_valkey);

    public async ValueTask InitializeAsync()
    {
        _valkey = await server.ConnectAsync();
        // The tests move their own clocks, and a sweep is for everybody.
        await _valkey.GetServers()[0].FlushDatabaseAsync();
    }

    public ValueTask DisposeAsync() => _valkey.DisposeAsync();

    private protected override async Task<string?> StatusAsync(Guid user) =>
        await _valkey.GetDatabase().HashGetAsync($"presence:state:{user}", "status");

    /// <summary>Not shared: gateways of other tests would settle these people by the real clock.</summary>
    public sealed class Server : ValkeyServer;
}
