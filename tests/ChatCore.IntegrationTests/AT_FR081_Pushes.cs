using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Notification.Application.Ports;
using ChatCore.Presence.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatCore.IntegrationTests;

/// <summary>FR-081, FR-082, BR-020, INV-41: who gets a push, when, and what it says (flow F10).</summary>
[Collection(PushTests.Name)]
public sealed class AT_FR081_Pushes(PushSystem push) : IAsyncDisposable
{
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(2);
    private readonly PushServices _services = new();
    private readonly MovedClock _clock = new();

    /// <summary>What still waits when a test ends, at times of its own clock, would keep the next ones waiting.</summary>
    public async ValueTask DisposeAsync()
    {
        _services.Dispose();
        await System.ExecuteAsync("DELETE FROM notification.pending_pushes");
    }

    private TestSystem System => push.System;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RoleHost StartWorker(params (string Key, string Value)[] settings) =>
        push.StartWorker(_services, _clock, settings: settings);

    private async Task<(User Me, User Other, Guid Group)> GroupAsync()
    {
        var (me, other) = (User.Create(), User.Create());
        return (me, other, await System.CreateGroupAsync(other, me));
    }

    /// <summary>A longer time than everything here takes, in which nothing has come.</summary>
    private async Task AssertSilentAsync(PushBrowser browser, int already = 0)
    {
        await push.SettledAsync();
        await Task.Delay(700, Token);
        await push.SettledAsync();
        Assert.Equal(already, _services.To(browser).Count);
    }

    private static string NameOf(User user) => "Person " + user.Id.ToString()[^4..];

    [Fact]
    public async Task Message_reaches_every_browser_of_the_others_and_none_of_the_sender()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var laptop = await push.SubscribeAsync(me);
        using var phone = await push.SubscribeAsync(me.OnAnotherDevice(), PushServices.OtherHost);
        using var ofSender = await push.SubscribeAsync(other.OnAnotherDevice());

        await System.SentAsync(other, group, "Chào \"bạn\"");

        foreach (var browser in (PushBrowser[])[laptop, phone])
        {
            var (title, body, tag) = Assert.Single(await PushSystem.ShownAsync(_services, browser, 1));
            // Two unread: the message that says the group was made counts in the list as well (BR-013).
            Assert.Equal("x · 2 tin mới", title);
            Assert.Equal($"{NameOf(other)}: Chào \"bạn\"", body);
            Assert.Equal(group.ToString(), tag);
        }

        await AssertSilentAsync(ofSender);
    }

    [Fact]
    public async Task Request_is_as_the_standards_say()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);

        await System.SentAsync(other, group, "x");

        await PushSystem.ShownAsync(_services, browser, 1);
        var request = Assert.Single(_services.To(browser));
        Assert.Equal("aes128gcm", request.Encoding);
        Assert.InRange(int.Parse(Header("TTL"), global::System.Globalization.CultureInfo.InvariantCulture), 200, 300);
        Assert.Equal("high", Header("Urgency"));
        Assert.Matches("^[A-Za-z0-9_-]{1,32}$", Header("Topic")); // RFC 8030 §5.4
        Assert.False(request.Headers.Contains("traceparent"));

        // RFC 8292
        Assert.Equal("vapid", request.Headers.Authorization!.Scheme);
        var fields = request.Headers.Authorization.Parameter!.Split(", ").ToDictionary(field => field[..1], field => field[2..]);
        Assert.Equal(VapidKeys.Current.Public, fields["k"]);
        var parts = fields["t"].Split('.');
        var point = Base64Url.DecodeFromChars(fields["k"]);
        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point[1..33], Y = point[33..] },
        });
        Assert.True(key.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256));
        var claims = JsonSerializer.Deserialize<JsonElement>(Base64Url.DecodeFromChars(parts[1]));
        Assert.Equal($"https://{PushServices.Host}", claims.GetProperty("aud").GetString());
        Assert.Equal(PushServices.Contact, claims.GetProperty("sub").GetString());
        var left = DateTimeOffset.FromUnixTimeSeconds(claims.GetProperty("exp").GetInt64()) - TimeProvider.System.GetUtcNow();
        Assert.InRange(left.TotalHours, 1, 24);

        string Header(string name) => Assert.Single(request.Headers.GetValues(name));
    }

    [Fact]
    public async Task INV41_burst_is_two_pushes_and_the_second_has_the_newest_text_and_the_right_number()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "1");
        await PushSystem.ShownAsync(_services, browser, 1);

        for (var message = 2; message <= 6; message++)
        {
            await System.SentAsync(other, group, $"{message}");
        }

        var shown = await PushSystem.ShownAsync(_services, browser, 2);
        Assert.Equal(("x · 7 tin mới", $"{NameOf(other)}: 6"), (shown[1].Title, shown[1].Body));
        Assert.Equal(shown[0].Tag, shown[1].Tag);
        var requests = _services.To(browser);
        Assert.InRange(requests[1].At - requests[0].At, _pause, _pause + TimeSpan.FromSeconds(3));
        Assert.Equal(
            requests[0].Headers.GetValues("Topic").Single(), requests[1].Headers.GetValues("Topic").Single());
        await Task.Delay(_pause, Token);
        await AssertSilentAsync(browser, already: 2);
    }

    [Fact]
    public async Task INV41_message_that_arrives_while_the_one_before_is_being_sent_comes_as_well()
    {
        var mayAnswer = new TaskCompletionSource();
        _services.Answer = async (_, cancellationToken) =>
        {
            await mayAnswer.Task.WaitAsync(cancellationToken);
            return PushServices.Status(HttpStatusCode.Created);
        };
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "1");
        await PushSystem.ShownAsync(_services, browser, 1);
        await System.SentAsync(other, group, "2");
        await EventSystem.EventuallyAsync(
            async () => await System.CountAsync(
                $"notification.pending_pushes WHERE user_id = '{me.Id}' AND due_at IS NOT NULL AND leased_until IS NOT NULL") == 1,
            "the second one is noted while the first is being sent");

        mayAnswer.SetResult();

        Assert.Equal($"{NameOf(other)}: 2", (await PushSystem.ShownAsync(_services, browser, 2))[1].Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Message_just_after_somebody_has_left_comes_30_seconds_later_also_when_the_worker_was_restarted(
        bool isRestarted)
    {
        var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await push.SeenAsync(me, _clock.GetUtcNow().AddSeconds(-1));
        await System.SentAsync(other, group, "Bạn còn đó không?");
        _clock.Move(27);
        await AssertSilentAsync(browser);
        if (isRestarted)
        {
            await worker.DisposeAsync();
            worker = StartWorker();
        }

        _clock.Move(4);

        Assert.Equal(
            $"{NameOf(other)}: Bạn còn đó không?", Assert.Single(await PushSystem.ShownAsync(_services, browser, 1)).Body);
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task Whoever_had_the_page_visible_after_it_arrived_gets_none_but_the_next_one_after_leaving()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await push.SeenAsync(me, _clock.GetUtcNow());
        await System.SentAsync(other, group, "seen");
        await push.SettledAsync();
        _clock.Move(20);
        await push.SeenAsync(me, _clock.GetUtcNow()); // Their page is still visible.
        _clock.Move(11);
        await AssertSilentAsync(browser);
        Assert.Equal(0, await System.CountAsync(
            $"notification.pending_pushes WHERE user_id = '{me.Id}' AND due_at IS NOT NULL"));

        _clock.Move(31); // Left long ago.
        await push.LeftAsync(me);
        await System.SentAsync(other, group, "not seen");
        Assert.Equal(
            $"{NameOf(other)}: not seen", Assert.Single(await PushSystem.ShownAsync(_services, browser, 1)).Body);
    }

    /// <summary>They saw it and left, and the worker was down when the second look was due.</summary>
    [Fact]
    public async Task Late_look_tells_nobody_what_they_have_seen_but_what_came_afterwards()
    {
        var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await push.SeenAsync(me, _clock.GetUtcNow());
        await System.SentAsync(other, group, "seen");
        await push.SettledAsync();
        await worker.DisposeAsync();
        _clock.Move(5);
        await push.SeenAsync(me, _clock.GetUtcNow());

        _clock.Move(120);
        await using var later = StartWorker();

        await AssertSilentAsync(browser);
        await push.LeftAsync(me);
        await System.SentAsync(other, group, "not seen");
        Assert.Equal(
            $"{NameOf(other)}: not seen", Assert.Single(await PushSystem.ShownAsync(_services, browser, 1)).Body);
    }

    /// <summary>The first message waits for the second look. The next one finds nobody and must not wait as long.</summary>
    [Fact]
    public async Task Whoever_is_away_by_now_is_not_kept_waiting_by_an_earlier_message()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await push.SeenAsync(me, _clock.GetUtcNow().AddSeconds(-20));
        await System.SentAsync(other, group, "1");
        await AssertSilentAsync(browser);
        _clock.Move(11);
        await AssertSilentAsync(browser);

        await System.SentAsync(other, group, "2");

        // The second look at the first message is 17 s away.
        Assert.Equal(
            $"{NameOf(other)}: 2", Assert.Single(await PushSystem.ShownAsync(_services, browser, 1, seconds: 9)).Body);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("muted")]
    [InlineData("removed")]
    public async Task What_has_changed_until_the_second_look_counts(string change)
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await push.SeenAsync(me, _clock.GetUtcNow());
        await System.SentAsync(other, group, "x");
        await push.SettledAsync();

        switch (change)
        {
            case "read":
                await System.ExecuteAsync($"""
                    UPDATE messaging.conversation_members SET last_delivered_seq = 2, last_read_seq = 2
                     WHERE conversation_id = '{group}' AND user_id = '{me.Id}'
                    """);
                break;
            case "muted":
                await MuteAsync(me, group, "infinity");
                break;
            default:
                await System.RemovedAsync(other, group, me);
                break;
        }

        _clock.Move(31);
        await AssertSilentAsync(browser);
    }

    [Theory]
    [InlineData("infinity")]
    [InlineData("2099-06-01T10:00:00Z")]
    public async Task FR082_muted_conversation_is_silent_and_turning_it_on_brings_nothing_old_back(string until)
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await MuteAsync(me, group, until);
        await System.SentAsync(other, group, "while muted");
        await AssertSilentAsync(browser);

        await MuteAsync(me, group, until: null);
        await AssertSilentAsync(browser);
        await System.SentAsync(other, group, "now");

        Assert.Equal($"{NameOf(other)}: now", Assert.Single(await PushSystem.ShownAsync(_services, browser, 1)).Body);
    }

    [Theory]
    [InlineData(280, 1)]
    [InlineData(301, 0)]
    public async Task Message_that_waited_for_the_worker_is_pushed_for_5_minutes(int age, int pushes)
    {
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "x");
        _clock.Move(age);

        await using var worker = StartWorker();

        if (pushes > 0)
        {
            await PushSystem.ShownAsync(_services, browser, pushes);
            var ttl = Assert.Single(Assert.Single(_services.To(browser)).Headers.GetValues("TTL"));
            Assert.InRange(int.Parse(ttl, global::System.Globalization.CultureInfo.InvariantCulture), 1, 20);
        }

        await AssertSilentAsync(browser, pushes);
    }

    [Fact]
    public async Task Former_members_and_events_of_the_group_give_none()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        var former = User.Create();
        await System.AddedAsync(other, group, former);
        using var ofFormer = await push.SubscribeAsync(former);
        using var mine = await push.SubscribeAsync(me);
        await System.RemovedAsync(other, group, former); // An event of the group itself.
        await AssertSilentAsync(mine);

        await System.SentAsync(other, group, "x");

        await PushSystem.ShownAsync(_services, mine, 1);
        await AssertSilentAsync(ofFormer);
    }

    [Fact]
    public async Task Event_of_the_group_does_not_take_the_place_of_what_somebody_wrote()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await push.SeenAsync(me, _clock.GetUtcNow());
        await System.SentAsync(other, group, "Chào");
        await System.AddedAsync(other, group, User.Create());

        _clock.Move(31);

        Assert.Equal($"{NameOf(other)}: Chào", Assert.Single(await PushSystem.ShownAsync(_services, browser, 1)).Body);
    }

    /// <summary>BR-019: as STORY-0208 will store it.</summary>
    [Fact]
    public async Task Request_that_is_not_accepted_gives_none()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.ExecuteAsync(
            $"UPDATE messaging.conversation_members SET request_state = 'pending' WHERE conversation_id = '{group}' AND user_id = '{me.Id}'");

        await System.SentAsync(other, group, "x");

        await AssertSilentAsync(browser);
    }

    [Fact]
    public async Task Own_language_and_own_choice_about_what_it_says()
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.ExecuteAsync(
            $"UPDATE identity.users SET locale = 'en', push_preview_enabled = false WHERE id = '{me.Id}'");

        await System.SentAsync(other, group, "secret");

        var (title, body, _) = Assert.Single(await PushSystem.ShownAsync(_services, browser, 1));
        Assert.Equal(("chat-core", "2 new messages in x"), (title, body));
    }

    /// <summary>A session that only runs out leaves no event, so it is looked at before anything is sent.</summary>
    [Theory]
    [InlineData("idle_expires_at")]
    [InlineData("absolute_expires_at")]
    public async Task Browser_of_an_expired_session_gets_nothing_and_is_forgotten(string limit)
    {
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var ofExpired = await push.SubscribeAsync(me);
        using var ofValid = await push.SubscribeAsync(me.OnAnotherDevice());
        foreach (var browser in (PushBrowser[])[ofExpired, ofValid])
        {
            await System.ExecuteAsync($"""
                INSERT INTO identity.devices (id, user_id, name)
                SELECT device_id, user_id, 'x' FROM notification.push_subscriptions WHERE endpoint = '{browser.Endpoint}';
                INSERT INTO identity.sessions
                  (id, user_id, device_id, refresh_family_hash, refresh_token_hash, idle_expires_at, absolute_expires_at)
                SELECT session_id, user_id, device_id, sha256(session_id::text::bytea), sha256(device_id::text::bytea),
                       now() + interval '1 day', now() + interval '1 day'
                  FROM notification.push_subscriptions WHERE endpoint = '{browser.Endpoint}'
                """);
        }

        await System.ExecuteAsync($"""
            UPDATE identity.sessions SET {limit} = now() - interval '1 s'
             WHERE id = (SELECT session_id FROM notification.push_subscriptions WHERE endpoint = '{ofExpired.Endpoint}')
            """);

        await System.SentAsync(other, group, "x");

        await PushSystem.ShownAsync(_services, ofValid, 1);
        await AssertSilentAsync(ofExpired);
        Assert.Equal(0, await push.CountAsync(ofExpired));
        Assert.Equal(1, await push.CountAsync(ofValid));
    }

    [Fact]
    public async Task Two_workers_tell_everybody_once()
    {
        await using var first = StartWorker();
        await using var second = StartWorker();
        var (owner, members) = (User.Create(), Enumerable.Range(0, 30).Select(_ => User.Create()).ToArray());
        var group = await System.CreateGroupAsync(owner, members);
        var browsers = await Task.WhenAll(members.Select(member => push.SubscribeAsync(member)));

        await System.SentAsync(owner, group, "x");

        foreach (var browser in browsers)
        {
            await PushSystem.ShownAsync(_services, browser, 1);
        }

        await push.SettledAsync();
        Assert.All(browsers, browser => Assert.Single(_services.To(browser)));
    }

    /// <summary>A worker that died in the middle of a look leaves its lease behind.</summary>
    [Fact]
    public async Task What_a_dead_worker_had_taken_is_taken_by_another_one()
    {
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "x");
        await System.ExecuteAsync($"""
            INSERT INTO notification.pending_pushes (user_id, conversation_id, leased_until, looked_at)
            VALUES ('{me.Id}', '{group}', now() + interval '45 s', now())
            """);
        await using var worker = StartWorker();
        await EventSystem.EventuallyAsync(
            async () => await System.CountAsync(
                $"notification.pending_pushes WHERE user_id = '{me.Id}' AND due_at IS NOT NULL") == 1,
            "the event is noted");
        await Task.Delay(2_500, Token); // Due after 1 s.
        Assert.Empty(_services.To(browser)); // The other one may still be at work.

        _clock.Move(46);

        await PushSystem.ShownAsync(_services, browser, 1);
    }

    /// <summary>Nothing new has arrived since, so only the lease says that something was left undone.</summary>
    [Fact]
    public async Task What_a_dead_worker_had_taken_is_taken_also_when_nothing_new_arrives()
    {
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await using var worker = StartWorker();
        await System.SentAsync(other, group, "x");
        await PushSystem.ShownAsync(_services, browser, 1);
        await push.SettledAsync();

        // As if it had died after sending and before it could store that.
        await System.ExecuteAsync($"""
            UPDATE notification.pending_pushes
               SET leased_until = now() + interval '45 s', due_at = NULL, done_seq = 0, last_push_at = NULL
             WHERE user_id = '{me.Id}'
            """);
        _clock.Move(46);

        var shown = await PushSystem.ShownAsync(_services, browser, 2);
        Assert.Equal(shown[0], shown[1]); // The same tag, so the second one takes the place of the first.
    }

    [Fact]
    public async Task Push_that_fails_all_the_time_is_given_up_when_the_message_is_5_minutes_old()
    {
        _services.AnswerWith(_ => PushServices.Status(HttpStatusCode.ServiceUnavailable));
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "x");
        await PushSystem.ShownAsync(_services, browser, 1);

        _clock.Move(301);

        await EventSystem.EventuallyAsync(
            async () => await System.CountAsync(
                $"notification.pending_pushes WHERE user_id = '{me.Id}' AND (due_at IS NOT NULL OR leased_until IS NOT NULL)") == 0,
            "nobody waits any more");
        var tried = _services.To(browser).Count;
        await Task.Delay(1_000, Token);
        Assert.Equal(tried, _services.To(browser).Count);
        Assert.InRange(tried, 1, 2);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 0)]
    [InlineData(HttpStatusCode.Gone, 0)]
    [InlineData(HttpStatusCode.BadRequest, 1)]
    [InlineData(HttpStatusCode.Found, 1)]
    public async Task Only_a_subscription_that_does_not_exist_any_more_is_deleted(HttpStatusCode answer, int left)
    {
        _services.AnswerWith(_ => PushServices.Status(answer));
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);

        await System.SentAsync(other, group, "x");

        await PushSystem.ShownAsync(_services, browser, 1);
        await AssertSilentAsync(browser, already: 1); // None of these is tried again.
        Assert.Equal(left, await push.CountAsync(browser));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Wrong_key_deletes_nothing_and_the_push_comes_when_it_is_right_again(HttpStatusCode refusal)
    {
        var isWrong = true;
        _services.AnswerWith(_ => PushServices.Status(isWrong ? refusal : HttpStatusCode.Created));
        using var logs = new LogRecorder();
        await using var worker = push.StartWorker(_services, _clock, logs);
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "x");
        await PushSystem.ShownAsync(_services, browser, 1);
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(logs.Entries.Any(entry => entry.Contains("RB-09", StringComparison.Ordinal))), "it is logged");
        Assert.Equal(1, await System.CountAsync(
            $"notification.push_subscriptions WHERE endpoint = '{browser.Endpoint}' AND failure_count = 0"));

        isWrong = false;

        await PushSystem.ShownAsync(_services, browser, 2);
        await AssertSilentAsync(browser, already: _services.To(browser).Count);
    }

    [Fact]
    public async Task Browser_is_left_alone_as_long_as_its_service_asks_and_the_others_go_on()
    {
        var isBusy = true;
        _services.AnswerWith(request => isBusy && request.Address.Contains(PushServices.OtherHost, StringComparison.Ordinal)
            ? PushServices.Status(HttpStatusCode.TooManyRequests, retryAfter: 120)
            : PushServices.Status(HttpStatusCode.Created));
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var works = await push.SubscribeAsync(me);
        using var limited = await push.SubscribeAsync(me.OnAnotherDevice(), PushServices.OtherHost);
        await System.SentAsync(other, group, "1");
        await PushSystem.ShownAsync(_services, works, 1);
        await PushSystem.ShownAsync(_services, limited, 1);

        // The waiting of one browser does not keep the next message from the other.
        await System.SentAsync(other, group, "2");
        Assert.Equal($"{NameOf(other)}: 2", (await PushSystem.ShownAsync(_services, works, 2, seconds: 6))[1].Body);
        Assert.Single(_services.To(limited));

        isBusy = false;
        _clock.Move(121);
        Assert.Equal($"{NameOf(other)}: 2", (await PushSystem.ShownAsync(_services, limited, 2, seconds: 10))[1].Body);
        await push.SettledAsync();
        Assert.Equal(2, _services.To(works).Count); // It had everything.
    }

    [Fact]
    public async Task Failure_is_tried_again_only_where_it_failed()
    {
        var failures = 2;
        _services.AnswerWith(request =>
            request.Address.Contains(PushServices.OtherHost, StringComparison.Ordinal) && Interlocked.Decrement(ref failures) >= 0
                ? PushServices.Status(HttpStatusCode.ServiceUnavailable)
                : PushServices.Status(HttpStatusCode.Created));
        await using var worker = StartWorker();
        var (me, other, group) = await GroupAsync();
        using var works = await push.SubscribeAsync(me);
        using var fails = await push.SubscribeAsync(me.OnAnotherDevice(), PushServices.OtherHost);

        await System.SentAsync(other, group, "x");

        await PushSystem.ShownAsync(_services, fails, 3);
        await AssertSilentAsync(fails, already: 3);
        Assert.Single(_services.To(works));
        Assert.Equal(1, await System.CountAsync(
            $"notification.push_subscriptions WHERE endpoint = '{fails.Endpoint}' AND failure_count = 0 AND last_success_at IS NOT NULL"));
    }

    /// <summary>More people than requests to one service at once, none of which it answers.</summary>
    [Fact]
    public async Task Service_that_does_not_answer_holds_up_nobody_else()
    {
        _services.Answer = async (request, cancellationToken) =>
        {
            if (request.Address.Contains(PushServices.OtherHost, StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return PushServices.Status(HttpStatusCode.Created);
        };
        await using var worker = StartWorker();
        var members = Enumerable.Range(0, 130).Select(_ => User.Create()).ToArray();
        var (owner, last) = (User.Create(), User.Create());
        var stuck = await System.CreateGroupAsync(owner, members);
        foreach (var each in members.Chunk(10))
        {
            await Task.WhenAll(each.Select(member => push.SubscribeAsync(member, PushServices.OtherHost)));
        }

        var works = await System.CreateGroupAsync(owner, last);
        using var browser = await push.SubscribeAsync(last);
        await System.SentAsync(owner, stuck, "x");
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(_services.Requests.Count >= 100), "the service has more to do than it gets");

        var watch = Stopwatch.StartNew();
        await System.SentAsync(owner, works, "x");
        await PushSystem.ShownAsync(_services, browser, 1);

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
        Assert.Equal(100, _services.Requests.Count(request => request.Address.Contains(PushServices.OtherHost, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task INV40_address_of_a_service_that_is_not_on_the_list_any_more_gets_nothing()
    {
        await using var worker = StartWorker(("Push:AllowedHosts", PushServices.OtherHost));
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        using var allowed = await push.SubscribeAsync(me.OnAnotherDevice(), PushServices.OtherHost);

        await System.SentAsync(other, group, "x");

        await PushSystem.ShownAsync(_services, allowed, 1);
        await AssertSilentAsync(browser);
    }

    [Fact]
    public async Task While_nobody_knows_who_is_active_nobody_is_told_and_nobody_forgotten()
    {
        var presence = new InterruptedPresence { IsAway = true };
        await using var worker = push.StartWorker(
            _services, _clock, configure: services => services.Replace(ServiceDescriptor.Singleton<IPresenceQuery>(presence)));
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "x");
        await EventSystem.EventuallyAsync(() => Task.FromResult(presence.Questions >= 2), "it has asked twice");
        Assert.Empty(_services.To(browser));

        presence.IsAway = false;

        await PushSystem.ShownAsync(_services, browser, 1);
    }

    [Fact]
    public async Task Short_interruption_of_the_database_does_not_cost_the_time_of_a_lease()
    {
        var failures = 1;
        await using var worker = push.StartWorker(_services, _clock, configure: services => services.Decorate<INotificationProfiles>(
            inner => new Interrupted<INotificationProfiles>(() => Interlocked.Decrement(ref failures) >= 0).Around(inner)));
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);

        await System.SentAsync(other, group, "x");

        await PushSystem.ShownAsync(_services, browser, 1, seconds: 12);
        Assert.True(failures < 0);
    }

    [Fact]
    public async Task What_was_sent_is_not_sent_again_when_the_notes_about_the_browser_cannot_be_stored()
    {
        await using var worker = push.StartWorker(_services, _clock, configure: services => services.Decorate<IPushSubscriptionStore>(
            inner => new Interrupted<IPushSubscriptionStore>(method => method == nameof(IPushSubscriptionStore.RecordAsync)).Around(inner)));
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await System.SentAsync(other, group, "x");
        await PushSystem.ShownAsync(_services, browser, 1);

        await push.SettledAsync();
        _clock.Move(46);

        await AssertSilentAsync(browser, already: 1);
    }

    [Fact]
    public async Task Success_elsewhere_does_not_shorten_what_a_push_service_has_asked_for()
    {
        var me = User.Create();
        using var browser = await push.SubscribeAsync(me);
        await using var worker = StartWorker();
        var store = worker.Services.GetRequiredService<IPushSubscriptionStore>();
        var id = Assert.Single(await store.FindAsync([me.Id], Token)).Id;
        var now = TimeProvider.System.GetUtcNow();
        await store.RecordAsync([new Attempt(id, IsReached: false, now.AddMinutes(10))], now, Token);

        await store.RecordAsync([new Attempt(id, IsReached: true, RetryAt: null)], now, Token);
        Assert.NotNull(Assert.Single(await store.FindAsync([me.Id], Token)).RetryAt);

        await store.RecordAsync([new Attempt(id, IsReached: true, RetryAt: null)], now.AddMinutes(11), Token);
        Assert.Null(Assert.Single(await store.FindAsync([me.Id], Token)).RetryAt);
    }

    [Fact]
    public async Task Switched_off_nothing_is_sent_and_nothing_waits()
    {
        await using var worker = StartWorker(("Features:notifications.push", "false"));
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);

        await System.SentAsync(other, group, "x");

        await AssertSilentAsync(browser);
        Assert.Equal(0, await System.CountAsync($"notification.pending_pushes WHERE user_id = '{me.Id}'"));
    }

    [Fact]
    public async Task Logs_and_spans_contain_neither_addresses_nor_keys_names_or_messages()
    {
        _services.AnswerWith(request => PushServices.Status(
            request.Address.Contains(PushServices.OtherHost, StringComparison.Ordinal)
                ? HttpStatusCode.InternalServerError
                : HttpStatusCode.Created));
        using var logs = new LogRecorder();
        await using var worker = push.StartWorker(_services, _clock, logs);
        var (me, other, group) = await GroupAsync();
        using var works = await push.SubscribeAsync(me);
        using var fails = await push.SubscribeAsync(me.OnAnotherDevice(), PushServices.OtherHost);

        await System.SentAsync(other, group, "a very secret text");

        await PushSystem.ShownAsync(_services, works, 1);
        await PushSystem.ShownAsync(_services, fails, 2);
        foreach (var secret in (string[])
            [works.Endpoint[^32..], fails.Endpoint[^32..], works.PublicKey, "secret text", NameOf(other), VapidKeys.Current.Private])
        {
            Assert.DoesNotContain(logs.Entries, entry => entry.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Rows_that_nobody_needs_any_more_go()
    {
        var (me, other, group) = await GroupAsync();
        using var browser = await push.SubscribeAsync(me);
        await using (var worker = StartWorker())
        {
            await System.SentAsync(other, group, "x");
            await PushSystem.ShownAsync(_services, browser, 1);
            await push.SettledAsync();
            Assert.Equal(1, await System.CountAsync($"notification.pending_pushes WHERE user_id = '{me.Id}'"));
        }

        _clock.Move(601);
        await using var later = StartWorker();

        await EventSystem.EventuallyAsync(
            async () => await System.CountAsync($"notification.pending_pushes WHERE user_id = '{me.Id}'") == 0, "it is deleted");
    }

    /// <summary>
    /// QS-020 made small: a test of the rules with their real times, not of the load. 20 people who are away, 2 messages in
    /// a second for 25 s.
    /// </summary>
    [Fact]
    public async Task QS020_busy_group_is_one_push_in_10_seconds_and_the_last_message_arrives()
    {
        await using var worker = push.StartWorker(_services, settings: ("Push:CoalesceSeconds", "10"));
        var (owner, members) = (User.Create(), Enumerable.Range(0, 20).Select(_ => User.Create()).ToArray());
        var group = await System.CreateGroupAsync(owner, members);
        var browsers = await Task.WhenAll(members.Select(member => push.SubscribeAsync(member)));
        for (var message = 1; message <= 50; message++)
        {
            await System.SentAsync(owner, group, $"{message}");
            await Task.Delay(500, Token);
        }

        var ended = TimeProvider.System.GetUtcNow();
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(browsers.All(browser => PushSystem.Shown(_services, browser) is [.., var last]
                && last.Body == $"{NameOf(owner)}: 50" && last.Title == "x · 51 tin mới")),
            "everybody has the last message",
            seconds: 20);

        foreach (var requests in browsers.Select(_services.To))
        {
            Assert.InRange(requests.Count, 3, 4);
            Assert.All(
                requests.Zip(requests.Skip(1)),
                pair => Assert.InRange((pair.Second.At - pair.First.At).TotalSeconds, 9.9, 15));
            Assert.InRange((requests[^1].At - ended).TotalSeconds, -11, 15);
        }
    }

    private async Task MuteAsync(User user, Guid conversation, string? until)
    {
        using var response = await System.CallAsync(
            HttpMethod.Patch, $"/v1/conversations/{conversation}/me", user, new { muted_until = until });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed class InterruptedPresence : IPresenceQuery
    {
        private int _questions;

        public volatile bool IsAway;

        public int Questions => Volatile.Read(ref _questions);

        public Task<IReadOnlyDictionary<Guid, LastVisible>> FindLastVisibleAsync(IReadOnlyCollection<Guid> userIds)
        {
            Interlocked.Increment(ref _questions);
            return IsAway
                ? Task.FromException<IReadOnlyDictionary<Guid, LastVisible>>(new TimeoutException("Valkey is away"))
                : Task.FromResult<IReadOnlyDictionary<Guid, LastVisible>>(new Dictionary<Guid, LastVisible>());
        }
    }
}
