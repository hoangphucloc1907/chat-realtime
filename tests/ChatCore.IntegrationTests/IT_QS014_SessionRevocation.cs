using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ChatCore.Realtime.Application;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>
/// QS-014, NFR-023, flow F16: when a session ends, its connections close with 4003 within 5 seconds, whichever gateway
/// holds them and whatever happens at the same time.
/// </summary>
[Collection(nameof(AccountTests))]
public sealed class IT_QS014_SessionRevocation(AccountSystem accounts, ITestOutputHelper output)
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Signing_out_closes_the_connection_with_4003_and_leaves_the_other_sessions_of_the_user_connected()
    {
        await using var gateway1 = accounts.Start("gateway");
        await using var gateway2 = accounts.Start("gateway");
        var email = await accounts.RegisterVerifiedAsync();
        var times = new List<double>();
        var stays = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await using var same = await accounts.ConnectAsync(gateway1, stays);
        for (var round = 0; round < 10; round++)
        {
            var ends = await TestSession.ReadAsync(await accounts.SignInAsync(email));
            await using var client = await accounts.ConnectAsync(round % 2 == 0 ? gateway1 : gateway2, ends);
            var closed = client.WaitForCloseAsync();
            var watch = Stopwatch.StartNew();

            using var response = await accounts.PostSessionAsync("logout", ends.Cookie, ends.AccessToken);

            Assert.Equal(4003, await closed);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        output.WriteLine($"Sign-out to 4003: median {times[5]:F0} ms, maximum {times[^1]:F0} ms, {times.Count} sign-outs");
        Assert.InRange(times[^1], 0, _limit.TotalMilliseconds);
        Assert.Empty(await same.DrainAsync());
    }

    /// <summary>
    /// ClientWebSocket answers the close frame by itself, so this client speaks TCP. Other close codes wait 5 seconds,
    /// which would be too long here.
    /// </summary>
    [Fact]
    public async Task Client_that_does_not_answer_the_close_frame_is_cut_after_2_seconds()
    {
        await using var gateway = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();
        var ticket = await accounts.TicketAsync(session.AccessToken);
        var token = TestContext.Current.CancellationToken;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(gateway.RealtimeUrl.Host, gateway.RealtimeUrl.Port, token);
        var stream = tcp.GetStream();
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes(string.Join(
                "\r\n",
                $"GET /rt/v1?ticket={ticket} HTTP/1.1",
                $"Host: {gateway.RealtimeUrl.Authority}",
                "Connection: Upgrade",
                "Upgrade: websocket",
                "Sec-WebSocket-Version: 13",
                "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==",
                "Sec-WebSocket-Protocol: chatcore.v1",
                $"Origin: {AccountSystem.AppUrl}",
                "",
                "")),
            token);
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        var head = "";
        stream.ReadTimeout = 10_000;
        while (!head.EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            head += (char)reader.ReadByte();
        }

        Assert.StartsWith("HTTP/1.1 101", head, StringComparison.Ordinal);

        using var response = await accounts.PostSessionAsync("logout", session.Cookie);
        // FIN and the opcode of a close frame, a length of 2, and the code.
        Assert.Equal([0x88, 2, 4003 >> 8, 4003 & 0xFF], reader.ReadBytes(4));
        var watch = Stopwatch.StartNew();
        try
        {
            Assert.Equal(0, await stream.ReadAsync(new byte[1], token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), token));
        }
        catch (IOException)
        {
            // Reset instead of closed.
        }

        output.WriteLine($"Close frame to the end of the connection: {watch.ElapsedMilliseconds} ms");
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3.5));
    }

    [Fact]
    public async Task Reuse_of_a_refresh_token_closes_the_connection_with_4003()
    {
        await using var gateway = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();
        await using var client = await accounts.ConnectAsync(gateway, session);
        await AgeAsync(300);
        using var refreshed = await accounts.PostSessionAsync("refresh", session.Cookie);
        await AgeAsync(11);
        var closed = client.WaitForCloseAsync();
        var watch = Stopwatch.StartNew();

        using var reused = await accounts.PostSessionAsync("refresh", session.Cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        Assert.Equal(4003, await closed);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);

        Task AgeAsync(int seconds) => accounts.System.ExecuteAsync(
            $"UPDATE identity.sessions SET refresh_issued_at = refresh_issued_at - interval '{seconds} seconds' WHERE id = '{session.SessionId}'");
    }

    [Fact]
    public async Task Password_reset_closes_the_connections_of_all_sessions_of_the_account_with_4003()
    {
        await using var gateway1 = accounts.Start("gateway");
        await using var gateway2 = accounts.Start("gateway");
        var email = await accounts.RegisterVerifiedAsync();
        var phone = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var laptop = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var token = await accounts.RequestResetAsync(email);
        await using var first = await accounts.ConnectAsync(gateway1, phone);
        await using var second = await accounts.ConnectAsync(gateway2, laptop);
        await using var somebodyElse = await accounts.ConnectAsync(gateway1, await accounts.SignInNewAsync());
        var closed = Task.WhenAll(first.WaitForCloseAsync(), second.WaitForCloseAsync());
        var watch = Stopwatch.StartNew();

        using var response = await accounts.ResetAsync(token, "a new and better password");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([4003, 4003], await closed);
        output.WriteLine($"Password reset to the last 4003: {watch.ElapsedMilliseconds} ms");
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
        Assert.Empty(await somebodyElse.DrainAsync());
    }

    [Fact]
    public async Task Password_change_closes_the_connections_of_the_other_sessions_with_4003_and_leaves_the_current_one()
    {
        await using var gateway1 = accounts.Start("gateway");
        await using var gateway2 = accounts.Start("gateway");
        var email = await accounts.RegisterVerifiedAsync();
        var here = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var phone = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var laptop = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await using var current = await accounts.ConnectAsync(gateway1, here);
        await using var first = await accounts.ConnectAsync(gateway1, phone);
        await using var second = await accounts.ConnectAsync(gateway2, laptop);
        var closed = Task.WhenAll(first.WaitForCloseAsync(), second.WaitForCloseAsync());
        var watch = Stopwatch.StartNew();

        using var response = await accounts.ChangeAsync(here, AccountSystem.Password, "a new and better password");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([4003, 4003], await closed);
        output.WriteLine($"Password change to the last 4003: {watch.ElapsedMilliseconds} ms");
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
        Assert.Empty(await current.DrainAsync());
    }

    [Fact]
    public async Task Connections_of_one_session_on_several_gateways_all_close()
    {
        // The route of the device names only the newest one; the older one is noticed at its next ping.
        await using var gateway1 = accounts.Start("gateway");
        await using var gateway2 = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();
        await using var old = await accounts.ConnectAsync(gateway1, session);
        await using var current = await accounts.ConnectAsync(gateway2, session);
        var closed = Task.WhenAll(old.WaitForCloseAsync(), current.WaitForCloseAsync());
        var watch = Stopwatch.StartNew();

        using var response = await accounts.PostSessionAsync("logout", session.Cookie);

        Assert.Equal([4003, 4003], await closed);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
    }

    [Fact]
    public async Task Session_that_ended_after_the_ticket_was_issued_gets_4003()
    {
        await using var gateway = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();
        var ticket = await accounts.TicketAsync(session.AccessToken);
        using var response = await accounts.PostSessionAsync("logout", session.Cookie);

        await using var client = await RealtimeClient.OpenAsync(gateway, ticket, AccountSystem.AppUrl);

        Assert.Equal(4003, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Session_that_ends_before_hello_gets_4003()
    {
        await using var gateway = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();
        await using var client = await RealtimeClient.OpenAsync(
            gateway, await accounts.TicketAsync(session.AccessToken), AccountSystem.AppUrl);
        await using var valkey = await accounts.Valkey.ConnectAsync();
        await EventSystem.EventuallyAsync(
            () => valkey.GetDatabase().KeyExistsAsync($"rt:session:{session.SessionId}"), "the gateway has registered it");
        var closed = client.WaitForCloseAsync();
        var watch = Stopwatch.StartNew();

        using var response = await accounts.PostSessionAsync("logout", session.Cookie);

        Assert.Equal(4003, await closed);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
    }

    /// <summary>The worst order: the event has been handled completely before the gateway registers the connection.</summary>
    [Fact]
    public async Task Session_that_ends_between_the_ticket_and_the_registration_gets_4003()
    {
        TestSession? session = null;
        HoldingRegistry? registry = null;
        await using var gateway = accounts.Start("gateway", services =>
        {
            var original = services.Single(service => service.ServiceType == typeof(IConnectionRegistry));
            services.Remove(original);
            services.AddSingleton<IConnectionRegistry>(provider => registry = new HoldingRegistry(
                (IConnectionRegistry)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!),
                async () =>
                {
                    using var response = await accounts.PostSessionAsync("logout", session!.Cookie);
                    await HandledAsync(session.SessionId);
                }));
        });
        session = await accounts.SignInNewAsync();

        await using var client = await RealtimeClient.OpenAsync(
            gateway, await accounts.TicketAsync(session.AccessToken), AccountSystem.AppUrl);

        Assert.Equal(4003, await client.WaitForCloseAsync());
        Assert.True(registry!.WasHeld);
    }

    [Fact]
    public async Task Signing_out_while_connecting_never_leaves_an_open_connection()
    {
        await using var gateway1 = accounts.Start("gateway");
        await using var gateway2 = accounts.Start("gateway");
        var email = await accounts.RegisterVerifiedAsync();
        for (var round = 0; round < 30; round++)
        {
            var session = await TestSession.ReadAsync(await accounts.SignInAsync(email));
            var ticket = await accounts.TicketAsync(session.AccessToken);
            var watch = Stopwatch.StartNew();

            var connecting = RealtimeClient.OpenAsync(
                round % 2 == 0 ? gateway1 : gateway2, ticket, AccountSystem.AppUrl);
            // From well before the handshake to after the registration.
            await Task.Delay(round % 10, TestContext.Current.CancellationToken);
            var signingOut = accounts.PostSessionAsync("logout", session.Cookie);
            await using var client = await connecting;
            try
            {
                await client.SendAsync(
                    "hello", new { client = new { name = "test", version = "1" }, capabilities = Array.Empty<string>() });
            }
            catch (System.Net.WebSockets.WebSocketException)
            {
                // Closed already.
            }

            Assert.Equal(4003, await client.WaitForCloseAsync());
            Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
            using var response = await signingOut;
        }
    }

    [Fact]
    public async Task Repeated_and_late_events_do_not_touch_the_next_session_of_the_same_device()
    {
        await using var gateway = accounts.Start("gateway");
        var email = await accounts.RegisterVerifiedAsync();
        var first = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        using var signedOut = await accounts.PostSessionAsync("logout", first.Cookie);
        await HandledAsync(first.SessionId);
        var second = await TestSession.ReadAsync(await accounts.SignInAsync(email, device: first.DeviceId));
        Assert.Equal(first.DeviceId, second.DeviceId);
        await using var client = await accounts.ConnectAsync(gateway, second);

        // The same event published again, and a copy with another ID that nobody has seen, an hour late.
        await accounts.System.ExecuteAsync($"""
            INSERT INTO platform.outbox_events (id, aggregate_type, aggregate_id, workspace_id, type, stream, payload, occurred_at)
            SELECT uuidv7(), aggregate_type, aggregate_id, workspace_id, type, stream, payload, occurred_at - interval '1 hour'
              FROM platform.outbox_events WHERE aggregate_id = '{first.SessionId}';
            UPDATE platform.outbox_events SET published_at = NULL WHERE aggregate_id = '{first.SessionId}';
            NOTIFY outbox
            """);
        await HandledAsync(first.SessionId, events: 2);

        Assert.Empty(await client.DrainAsync());
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(second.AccessToken));
        var closed = client.WaitForCloseAsync();
        using var last = await accounts.PostSessionAsync("logout", second.Cookie);
        Assert.Equal(4003, await closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Session_that_ended_while_Valkey_was_away_is_closed_and_refused_once_it_is_back(bool dataLost)
    {
        await using var gateway = accounts.Start("gateway");
        var (ends, stays) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        await using var client = await accounts.ConnectAsync(gateway, ends);
        await using var other = await accounts.ConnectAsync(gateway, stays);
        var closed = client.WaitForCloseAsync(TimeSpan.FromSeconds(60));

        await accounts.Valkey.KillAsync();
        using (var response = await accounts.PostSessionAsync("logout", ends.Cookie))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(ends.AccessToken));
        await (dataLost ? accounts.Valkey.StartEmptyAsync() : accounts.Valkey.StartAgainAsync());
        var watch = Stopwatch.StartNew();

        Assert.Equal(4003, await closed);
        // Not waiting for the next regular check, which can be 20 seconds away.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        output.WriteLine($"Valkey back ({(dataLost ? "empty" : "with its data")}) to 4003: {watch.ElapsedMilliseconds} ms");
        await using var valkey = await accounts.Valkey.ConnectAsync();
        // Not PostgreSQL is asked now: the key is there, for as long as any access token can live.
        var lifetime = await valkey.GetDatabase().KeyTimeToLiveAsync($"auth:revoked:{ends.SessionId}");
        Assert.InRange(lifetime!.Value, TimeSpan.FromMinutes(6), TimeSpan.FromMinutes(16));
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(ends.AccessToken));
        // The other connection only learns that something may be missing.
        Assert.All(
            await other.DrainAsync(), frame => Assert.Equal("resync_required", frame.GetProperty("type").GetString()));
        await EventSystem.EventuallyAsync(
            async () => await accounts.UseAsync(stays.AccessToken) == HttpStatusCode.OK, "the other session goes on");
        // The api writes it again within 30 seconds; the next test does not have to wait for that.
        await valkey.GetDatabase().StringSetAsync("system:data_epoch", 1);
    }

    [Fact]
    public async Task Session_that_expires_loses_its_connection()
    {
        await using var gateway = accounts.Start("gateway");
        var (expires, stays) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.sessions SET idle_expires_at = now() + interval '3 seconds' WHERE id = '{expires.SessionId}'");
        await using var client = await accounts.ConnectAsync(gateway, expires);
        await using var other = await accounts.ConnectAsync(gateway, stays);
        await Task.Delay(3_500, TestContext.Current.CancellationToken);

        gateway.Services.GetRequiredService<SessionGuard>().CheckSoon();

        // Not 4003: the session may have been extended by a refresh, which the client finds out with the next ticket.
        Assert.Equal(1001, await client.WaitForCloseAsync());
        Assert.Empty(await other.DrainAsync());
        using var response = await accounts.RequestTicketAsync(expires.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Gateway_that_could_not_look_for_longer_than_the_keys_live_lets_every_client_connect_again()
    {
        var time = new ShiftedTime();
        await using var gateway = accounts.Start(
            "gateway", services => services.AddSingleton<TimeProvider>(time));
        var (ended, active) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        await using var first = await accounts.ConnectAsync(gateway, ended);
        await using var second = await accounts.ConnectAsync(gateway, active);
        var guard = gateway.Services.GetRequiredService<SessionGuard>();
        guard.CheckSoon();
        Assert.Empty(await second.DrainAsync());

        time.Offset = TimeSpan.FromMinutes(17);
        guard.CheckSoon();

        Assert.Equal([1001, 1001], await Task.WhenAll(first.WaitForCloseAsync(), second.WaitForCloseAsync()));
        await using var again = await accounts.ConnectAsync(gateway, active);
        guard.CheckSoon();
        Assert.Empty(await again.DrainAsync());
    }

    [Fact]
    public async Task Ended_session_gets_no_ticket_after_Valkey_has_lost_the_list()
    {
        var session = await accounts.SignInNewAsync();
        using var signedOut = await accounts.PostSessionAsync("logout", session.Cookie);
        await HandledAsync(session.SessionId);
        await using var valkey = await accounts.Valkey.ConnectAsync();
        Assert.True(await valkey.GetDatabase().KeyDeleteAsync($"auth:revoked:{session.SessionId}"));

        using var response = await accounts.RequestTicketAsync(session.AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Entry_for_the_gateway_matches_the_contract()
    {
        await using var gateway = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();
        await using var client = await accounts.ConnectAsync(gateway, session);
        await using var valkey = await accounts.Valkey.ConnectAsync();
        var database = valkey.GetDatabase();
        var id = Assert.Single(await database.SetMembersAsync($"rt:session:{session.SessionId}"));

        using var response = await accounts.PostSessionAsync("logout", session.Cookie);
        Assert.Equal(4003, await client.WaitForCloseAsync());

        var entry = Assert.Single(await database.StreamRangeAsync($"rt:gw:{id}"));
        Assert.Empty(Contract.Current.FindInGatewayControl(
            entry.Values.ToDictionary(field => $"{field.Name}", field => $"{field.Value}")));
    }

    private Task HandledAsync(Guid session, int events = 1) => EventSystem.EventuallyAsync(
        async () => await accounts.QueryAsync<long>(
            $"""
            SELECT count(*) FROM platform.outbox_events e JOIN platform.processed_events p ON p.event_id = e.id
             WHERE e.aggregate_id = '{session}' AND e.published_at IS NOT NULL AND p.consumer = 'realtime-control'
            """) == events,
        "the worker has handled the end of the session");

    /// <summary>The clock can jump; timers go on as usual.</summary>
    private sealed class ShiftedTime : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;

        public override long GetTimestamp() =>
            System.GetTimestamp() + (long)(Offset.TotalSeconds * TimestampFrequency);
    }

    /// <summary>Lets the test do something just before the first connection is registered.</summary>
    private sealed class HoldingRegistry(IConnectionRegistry inner, Func<Task> before) : IConnectionRegistry
    {
        public bool WasHeld { get; private set; }

        public async Task RegisterSessionAsync(Guid sessionId)
        {
            if (!WasHeld)
            {
                WasHeld = true;
                await before();
            }

            await inner.RegisterSessionAsync(sessionId);
        }

        public Task RegisterAsync(Guid userId, Guid deviceId, Guid connectionId) =>
            inner.RegisterAsync(userId, deviceId, connectionId);

        public Task<bool> RefreshAsync(Guid userId, Guid deviceId, Guid connectionId) =>
            inner.RefreshAsync(userId, deviceId, connectionId);

        public Task RemoveAsync(Guid userId, Guid deviceId, Guid connectionId) =>
            inner.RemoveAsync(userId, deviceId, connectionId);

        public Task AnnounceAsync() => inner.AnnounceAsync();

        public Task WithdrawAsync() => inner.WithdrawAsync();

        public Task<int?> GetDataEpochAsync() => inner.GetDataEpochAsync();
    }
}
