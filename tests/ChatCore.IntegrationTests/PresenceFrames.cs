using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>What a viewer was told about somebody.</summary>
public sealed record Seen(string Status, DateTimeOffset? LastSeenAt)
{
    public static readonly Seen Online = new("online", null);
    public static readonly Seen Hidden = new("hidden", null);
}

/// <summary>A client that subscribes to people and remembers what it was told, in order.</summary>
public sealed class Viewer(RealtimeClient client) : IAsyncDisposable
{
    public const string Capability = "presence.v1";

    /// <summary>All frames about people, the oldest first, with the time of arrival.</summary>
    public List<(Guid User, Seen Seen, TimeSpan At)> Frames { get; } = [];

    /// <summary>What a client shows: the last frame about each.</summary>
    public Dictionary<Guid, Seen> Shown { get; } = [];

    public RealtimeClient Client => client;

    private readonly Stopwatch _watch = Stopwatch.StartNew();

    public TimeSpan Now => _watch.Elapsed;

    public static async Task<Viewer> OpenAsync(RoleHost gateway, User user) =>
        new(await RealtimeClient.ConnectAsync(gateway, user, Capability));

    public static async Task<Viewer> OpenAsync(RoleHost gateway, User user, params Guid[] people)
    {
        var viewer = await OpenAsync(gateway, user);
        await viewer.SubscribeAsync(people);
        return viewer;
    }

    public Task<Guid> SubscribeAsync(params Guid[] people) =>
        client.SendAsync("presence_subscribe", new { user_ids = people });

    /// <summary>Until this is the last thing that was told about the person.</summary>
    public async Task<Seen> WaitAsync(Guid user, string status, TimeSpan limit)
    {
        var started = _watch.Elapsed;
        while (Shown.GetValueOrDefault(user)?.Status != status)
        {
            var left = limit - (_watch.Elapsed - started);
            Assert.True(left > TimeSpan.Zero, $"Not {status} after {limit}, but {Shown.GetValueOrDefault(user)}");
            try
            {
                Read(await client.ReceiveAsync(left));
            }
            catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                Assert.Fail($"Not {status} after {limit}, but {Shown.GetValueOrDefault(user)}");
            }
        }

        return Shown[user];
    }

    /// <summary>Waits, and then takes in everything that has arrived.</summary>
    public async Task ListenAsync(TimeSpan time)
    {
        var until = _watch.Elapsed + time;
        while (_watch.Elapsed < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            foreach (var frame in await client.DrainAsync())
            {
                Read(frame);
            }
        }
    }

    public ValueTask DisposeAsync() => client.DisposeAsync();

    private void Read(JsonElement frame)
    {
        if (frame.GetProperty("type").GetString() != "presence")
        {
            return; // Messages about members, in tests that change them.
        }

        var data = frame.GetProperty("data");
        var user = data.GetProperty("user_id").GetGuid();
        var at = data.TryGetProperty("last_seen_at", out var seen) ? seen.GetString() : null;
        Shown[user] = new Seen(
            data.GetProperty("status").GetString()!,
            at is null ? null : DateTimeOffset.Parse(at, CultureInfo.InvariantCulture));
        Frames.Add((user, Shown[user], _watch.Elapsed));
    }
}
