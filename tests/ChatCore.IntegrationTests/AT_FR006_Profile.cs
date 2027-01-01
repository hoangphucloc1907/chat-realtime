using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace ChatCore.IntegrationTests;

/// <summary>FR-006, BR-001: the profile and the settings of the signed-in user, and changing the username.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR006_Profile(AccountSystem accounts)
{
    private const string Me = "/v1/me";
    private const string Username = "/v1/me/username";
    private const int Rounds = 5;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Profile_shows_the_account_as_the_sign_in_does()
    {
        var user = await accounts.SignInNewAsync();

        using var response = await SendAsync(HttpMethod.Get, Me, user);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var profile = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(user.Body.GetProperty("user").GetRawText(), profile.GetRawText());
    }

    [Fact]
    public async Task Changed_profile_and_settings_are_stored_and_announced_without_their_values()
    {
        var user = await accounts.SignInNewAsync();

        using var response = await PatchAsync(
            user,
            """
            {"display_name":"  Trần   Thị Bích 👩‍💻 ","locale":"vi","presence_hidden":true,"push_preview_enabled":false,
             "avatar_attachment_id":null}
            """);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal("Trần Thị Bích 👩‍💻", answer.GetProperty("display_name").GetString());
        Assert.Equal("vi", answer.GetProperty("locale").GetString());
        Assert.True(answer.GetProperty("presence_hidden").GetBoolean());
        Assert.False(answer.GetProperty("push_preview_enabled").GetBoolean());
        Assert.Equal(answer.GetRawText(), (await ProfileAsync(user)).GetRawText());
        Assert.Equal(["display_name,presence_hidden"], await EventsAsync(user));
    }

    [Fact]
    public async Task Fields_that_are_left_out_stay_and_no_change_is_not_announced()
    {
        var user = await accounts.SignInNewAsync();
        var before = await ProfileAsync(user);

        using var empty = await PatchAsync(user, "{}");
        using var same = await PatchAsync(user, $$"""{"display_name":"{{before.GetProperty("display_name").GetString()}}"}""");
        using var language = await PatchAsync(user, """{"locale":"vi"}""");

        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(HttpStatusCode.OK, language.StatusCode);
        var after = await ProfileAsync(user);
        Assert.Equal(before.GetRawText().Replace("\"locale\":\"en\"", "\"locale\":\"vi\"", StringComparison.Ordinal), after.GetRawText());
        Assert.Empty(await EventsAsync(user)); // Nobody else needs to know the language.
    }

    [Fact]
    public async Task Two_changes_of_different_fields_at_once_both_count()
    {
        var user = await accounts.SignInNewAsync();

        for (var round = 0; round < Rounds; round++)
        {
            var value = round % 2 == 0;
            var responses = await Task.WhenAll(
                PatchAsync(user, JsonSerializer.Serialize(new { presence_hidden = value })),
                PatchAsync(user, JsonSerializer.Serialize(new { push_preview_enabled = !value })));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            var profile = await ProfileAsync(user);
            Assert.Equal(value, profile.GetProperty("presence_hidden").GetBoolean());
            Assert.Equal(!value, profile.GetProperty("push_preview_enabled").GetBoolean());
        }
    }

    [Theory]
    [InlineData("""{"display_name":null}""", "/display_name", "required")]
    [InlineData("""{"display_name":""}""", "/display_name", "required")]
    [InlineData("""{"display_name":" \u3000\u00a0"}""", "/display_name", "required")]
    [InlineData("""{"display_name":5}""", "/display_name", "invalid_format")]
    [InlineData("""{"display_name":"\ud800"}""", "/display_name", "invalid_format")]
    [InlineData("""{"display_name":"a\u0000b"}""", "/display_name", "invalid_format")]
    [InlineData("""{"display_name":"Ad\u200bmin"}""", "/display_name", "invalid_format")]
    [InlineData("""{"display_name":"\u202enimdA"}""", "/display_name", "invalid_format")]
    [InlineData("""{"display_name":"\u3164"}""", "/display_name", "invalid_format")]
    [InlineData("""{"display_name":"12345678901234567890123456789012345678901234567890123456789012345"}""", "/display_name", "too_long")]
    [InlineData("""{"locale":"fr"}""", "/locale", "unsupported")]
    [InlineData("""{"locale":null}""", "/locale", "required")]
    [InlineData("""{"locale":["vi"]}""", "/locale", "invalid_format")]
    [InlineData("""{"presence_hidden":null}""", "/presence_hidden", "required")]
    [InlineData("""{"presence_hidden":"true"}""", "/presence_hidden", "invalid_format")]
    [InlineData("""{"push_preview_enabled":1}""", "/push_preview_enabled", "invalid_format")]
    [InlineData("""{"avatar_attachment_id":"0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e5f"}""", "/avatar_attachment_id", "not_found")]
    [InlineData("""{"avatar_attachment_id":"cat.jpg"}""", "/avatar_attachment_id", "invalid_format")]
    [InlineData("""{"avatar_attachment_id":7}""", "/avatar_attachment_id", "invalid_format")]
    public async Task Invalid_field_is_named_and_nothing_changes(string body, string field, string code)
    {
        var user = await accounts.SignInNewAsync();
        var before = await ProfileAsync(user);

        // With a valid field next to it, which must not be stored either.
        using var response = await PatchAsync(
            user, body.Contains("presence_hidden", StringComparison.Ordinal) ? body : body[..^1] + ""","presence_hidden":true}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
        Assert.Equal(field, error.GetProperty("pointer").GetString());
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.Equal(before.GetRawText(), (await ProfileAsync(user)).GetRawText());
        Assert.Empty(await EventsAsync(user));
    }

    [Fact]
    public async Task Registration_applies_the_same_rule_to_the_display_name()
    {
        var (email, token) = await accounts.RegisterNewAsync();

        foreach (var name in new[] { "\u202enimdA", "Ad\u200bmin", "\u3164", "\u200d", "\u2800" })
        {
            using var refused = await accounts.CompleteAsync(token, displayName: name);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(refused)).GetProperty("errors")[0];
            Assert.Equal("/display_name", error.GetProperty("pointer").GetString());
        }

        using var response = await accounts.CompleteAsync(token, displayName: "  علی\u200cرضا  👨‍👩‍👧 ");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("علی\u200cرضا 👨‍👩‍👧", await accounts.QueryAsync<string>(
            $"SELECT display_name FROM identity.users WHERE id = '{await accounts.UserIdAsync(email)}'"));
    }

    [Theory]
    [InlineData("GET", Me)]
    [InlineData("PATCH", Me)]
    [InlineData("PUT", Username)]
    public async Task Without_a_valid_token_of_an_active_account_the_answer_is_401(string method, string path)
    {
        var user = await accounts.SignInNewAsync();
        var body = path == Username ? """{"username":"somebody_else"}""" : """{"presence_hidden":true}""";

        using var anonymous = await SendAsync(new HttpMethod(method), path, token: null, body);
        using var forged = await SendAsync(new HttpMethod(method), path, user.AccessToken + "x", body);
        await accounts.System.ExecuteAsync($"UPDATE identity.users SET status = 'locked' WHERE id = '{user.UserId}'");
        using var locked = await SendAsync(new HttpMethod(method), path, user, body);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Empty(await EventsAsync(user));
    }

    [Fact]
    public async Task Nobody_can_change_somebody_else_or_a_field_that_is_not_theirs_to_set()
    {
        var (user, other) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        var (before, othersBefore) = (await ProfileAsync(user), await ProfileAsync(other));
        var fields = $$"""
            "id":"{{other.UserId}}","user_id":"{{other.UserId}}","email":"new@example.test","status":"locked","platform_role":"admin"
            """;

        using var patched = await PatchAsync(user, $$"""{{{fields}},"username":"{{AccountSystem.NewUsername()}}"}""");
        using var named = await SendAsync(
            HttpMethod.Put, Username, user, $$"""{{{fields}},"username":"{{NameOf(before)}}"}""");

        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Equal(HttpStatusCode.OK, named.StatusCode);
        Assert.Equal(before.GetRawText(), (await ProfileAsync(user)).GetRawText());
        Assert.Equal(othersBefore.GetRawText(), (await ProfileAsync(other)).GetRawText());
    }

    [Theory]
    [InlineData("PATCH", Me)]
    [InlineData("PUT", Username)]
    public async Task Body_that_cannot_be_read_is_refused_as_the_contract_says(string method, string path)
    {
        var user = await accounts.SignInNewAsync();

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await SendBodyAsync("x", "text/plain"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await SendBodyAsync($"\"{new string('x', 70_000)}\"", "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendBodyAsync("[1]", "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendBodyAsync("null", "application/json"));

        async Task<HttpStatusCode> SendBodyAsync(string body, string mediaType)
        {
            using var response = await SendAsync(new HttpMethod(method), path, user.AccessToken, body, mediaType);
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task Given_the_feature_is_switched_off_nothing_can_be_changed_but_the_profile_can_be_read()
    {
        var api = accounts.Start("api", ("Features:accounts.profile", "false"));
        var user = await accounts.SignInNewAsync();

        using var read = await SendAsync(HttpMethod.Get, Me, user, api: api);
        using var patched = await SendAsync(HttpMethod.Patch, Me, user, "{}", api);
        using var named = await PutAsync(user, AccountSystem.NewUsername(), api);

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, patched.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, named.StatusCode);
    }

    [Fact]
    public async Task Changing_the_profile_again_and_again_is_limited()
    {
        // Every change is an event, in the same outbox as the messages.
        var api = accounts.Start(
            "api", ("RateLimits:UpdateProfilePerUser:Permits", "1"), ("RateLimits:UpdateProfilePerUser:Seconds", "86400"));
        var user = await accounts.SignInNewAsync();

        using var first = await SendAsync(HttpMethod.Patch, Me, user, """{"presence_hidden":true}""", api);
        using var second = await SendAsync(HttpMethod.Patch, Me, user, """{"presence_hidden":false}""", api);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.NotNull(second.Headers.RetryAfter);
        Assert.Single(await EventsAsync(user));
    }

    // ---------------------------------------------------------------- BR-001

    [Fact]
    public async Task Username_can_be_changed_once_in_30_days()
    {
        var user = await accounts.SignInNewAsync();
        var (first, second) = (AccountSystem.NewUsername(), AccountSystem.NewUsername());

        using var changed = await PutAsync(user, first);
        using var again = await PutAsync(user, second);
        await PassDaysAsync(user, 29.9);
        using var early = await PutAsync(user, second);
        await PassDaysAsync(user, 0.2);
        using var later = await PutAsync(user, second);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(first, NameOf(await FLOW_F02_SendAcrossGateways.ReadAsync(changed)));
        await AssertTooEarlyAsync(again, TimeSpan.FromDays(30));
        await AssertTooEarlyAsync(early, TimeSpan.FromDays(0.1));
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        Assert.Equal(second, NameOf(await ProfileAsync(user)));
        Assert.Equal(["username", "username"], await EventsAsync(user));
    }

    [Fact]
    public async Task Sending_the_current_username_again_succeeds_and_is_not_a_change()
    {
        var user = await accounts.SignInNewAsync();

        using var same = await PutAsync(user, NameOf(await ProfileAsync(user))!);
        var next = AccountSystem.NewUsername();
        using var changed = await PutAsync(user, next);
        using var repeated = await PutAsync(user, next); // The client did not receive the first answer.

        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(["username"], await EventsAsync(user));
    }

    [Fact]
    public async Task First_username_of_an_account_from_before_STORY_0109_is_not_a_change()
    {
        var user = await accounts.SignInNewAsync();
        await accounts.System.ExecuteAsync($"UPDATE identity.users SET username = NULL WHERE id = '{user.UserId}'");

        using var first = await PutAsync(user, AccountSystem.NewUsername());
        using var corrected = await PutAsync(user, AccountSystem.NewUsername());

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
    }

    [Fact]
    public async Task Old_username_is_held_for_30_days_against_a_change_and_a_registration()
    {
        var (owner, other) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        var old = NameOf(await ProfileAsync(owner))!;
        var othersName = NameOf(await ProfileAsync(other));
        var (email, link) = await accounts.RegisterNewAsync();
        using var released = await PutAsync(owner, AccountSystem.NewUsername());
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);

        await PassDaysAsync(owner, 29.9);
        using var change = await PutAsync(other, old);
        using var registration = await accounts.CompleteAsync(link, username: old);

        await AssertTakenAsync(change);
        await AssertTakenAsync(registration);
        Assert.Equal(othersName, NameOf(await ProfileAsync(other)));
        Assert.Equal("unverified", await accounts.StatusAsync(email));

        await PassDaysAsync(owner, 0.2);
        using var afterwards = await accounts.CompleteAsync(link, username: old);
        Assert.Equal(HttpStatusCode.NoContent, afterwards.StatusCode);
        Assert.Equal(0, await accounts.QueryAsync<long>($"SELECT count(*) FROM identity.username_holds WHERE username::text = '{old}'"));
    }

    [Fact]
    public async Task Hold_does_not_stop_the_previous_owner_but_the_limit_of_one_change_does()
    {
        var user = await accounts.SignInNewAsync();
        var old = NameOf(await ProfileAsync(user))!;
        using var changed = await PutAsync(user, AccountSystem.NewUsername());

        using var early = await PutAsync(user, old);
        // Only the limit has passed, not the hold.
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.users SET username_changed_at = username_changed_at - interval '30 days' WHERE id = '{user.UserId}'");
        using var later = await PutAsync(user, old);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await AssertTooEarlyAsync(early, TimeSpan.FromDays(30));
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Theory]
    [InlineData("""{"username":"Abc"}""", "invalid_format")]
    [InlineData("""{"username":"ab"}""", "invalid_format")]
    [InlineData("""{"username":"abc."}""", "invalid_format")]
    [InlineData("""{"username":null}""", "required")]
    [InlineData("{}", "required")]
    public async Task Username_that_does_not_follow_BR001_is_refused(string body, string code)
    {
        var user = await accounts.SignInNewAsync();

        using var response = await SendAsync(HttpMethod.Put, Username, user, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
        Assert.Equal("/username", error.GetProperty("pointer").GetString());
        Assert.Equal(code, error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Trying_out_usernames_is_limited()
    {
        var api = accounts.Start(
            "api", ("RateLimits:ChangeUsernamePerUser:Permits", "1"), ("RateLimits:ChangeUsernamePerUser:Seconds", "86400"));
        var (user, other) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        var taken = NameOf(await ProfileAsync(other))!;

        using var first = await PutAsync(user, taken, api);
        using var second = await PutAsync(user, taken, api);

        await AssertTakenAsync(first);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.NotNull(second.Headers.RetryAfter);
    }

    // ---------------------------------------------------------------- at the same time

    [Fact]
    public async Task Of_several_people_who_want_one_username_at_once_one_gets_it()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var users = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => accounts.SignInNewAsync()));
            var username = AccountSystem.NewUsername();

            // The last one in capitals: refused because of the form, whoever is first.
            var responses = await Task.WhenAll(users.Select((user, index) =>
                PutAsync(user, index == 3 ? username.ToUpperInvariant() : username)));

            Assert.Equal(HttpStatusCode.BadRequest, responses[3].StatusCode);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Equal(2, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
            Assert.Equal(1, await CountOwnersAsync(username));
        }
    }

    [Fact]
    public async Task Database_treats_usernames_in_different_case_as_the_same()
    {
        // The API and a constraint refuse capitals; without the constraint the index and the hold still have to compare them.
        var (user, other) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        var name = NameOf(await ProfileAsync(user))!;
        await using var connection = new NpgsqlConnection(accounts.System.AdminConnectionString);
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token); // Rolled back.
        await RunAsync("ALTER TABLE identity.users DROP CONSTRAINT users_username_check");
        await RunAsync($"INSERT INTO identity.username_holds (workspace_id, username, user_id, held_until) SELECT workspace_id, 'held.name', id, now() FROM identity.users WHERE id = '{user.UserId}'");
        await RunAsync("SAVEPOINT before");

        var taken = await Assert.ThrowsAsync<PostgresException>(() =>
            RunAsync($"UPDATE identity.users SET username = '{name.ToUpperInvariant()}' WHERE id = '{other.UserId}'"));
        await RunAsync("ROLLBACK TO before");
        var held = await Assert.ThrowsAsync<PostgresException>(() =>
            RunAsync($"INSERT INTO identity.username_holds (workspace_id, username, user_id, held_until) SELECT workspace_id, 'HELD.name', id, now() FROM identity.users WHERE id = '{user.UserId}'"));

        Assert.Equal("users_username_uq", taken.ConstraintName);
        Assert.Equal("username_holds_pkey", held.ConstraintName);

        async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(Token);
        }
    }

    [Fact]
    public async Task Of_several_changes_of_one_person_at_once_one_counts()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var user = await accounts.SignInNewAsync();
            var names = Enumerable.Range(0, 4).Select(_ => AccountSystem.NewUsername()).ToArray();

            var responses = await Task.WhenAll(names.Select(name => PutAsync(user, name)));

            var winner = Assert.Single(Enumerable.Range(0, 4), index => responses[index].StatusCode == HttpStatusCode.OK);
            Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.UnprocessableEntity));
            Assert.Equal(names[winner], NameOf(await ProfileAsync(user)));
            Assert.Equal(["username"], await EventsAsync(user));
            Assert.Equal(1, await accounts.QueryAsync<long>(
                $"SELECT count(*) FROM identity.username_holds WHERE user_id = '{user.UserId}'"));
        }
    }

    [Fact]
    public async Task Of_a_registration_and_a_change_that_want_one_username_at_once_one_gets_it()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var user = await accounts.SignInNewAsync();
            var (_, link) = await accounts.RegisterNewAsync();
            var username = AccountSystem.NewUsername();

            var responses = await Task.WhenAll(
                accounts.CompleteAsync(link, username: username), PutAsync(user, username));

            Assert.Single(responses, response => response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent);
            await AssertTakenAsync(Assert.Single(responses, response => !response.IsSuccessStatusCode));
            Assert.Equal(1, await CountOwnersAsync(username));
        }
    }

    [Fact]
    public async Task Registration_and_change_that_want_a_held_username_at_once_are_both_refused()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (owner, user) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
            var (_, link) = await accounts.RegisterNewAsync();
            var held = NameOf(await ProfileAsync(owner))!;
            using var released = await PutAsync(owner, AccountSystem.NewUsername());

            var responses = await Task.WhenAll(accounts.CompleteAsync(link, username: held), PutAsync(user, held));

            await AssertTakenAsync(responses[0]);
            await AssertTakenAsync(responses[1]);
            Assert.Equal(0, await CountOwnersAsync(held));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Username_that_is_given_up_at_this_moment_is_already_held(bool isRegistration)
    {
        var (owner, user) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        var (_, link) = await accounts.RegisterNewAsync();
        var name = NameOf(await ProfileAsync(owner))!;
        Task<HttpResponseMessage> release, take;
        await using (var connection = new NpgsqlConnection(accounts.System.AdminConnectionString))
        {
            await connection.OpenAsync(Token);
            await using var transaction = await connection.BeginTransactionAsync(Token);
            // Stops the owner's change after it has written the new name and before its commit.
            await using var stop = new NpgsqlCommand("LOCK TABLE platform.outbox_events IN SHARE MODE", connection, transaction);
            await stop.ExecuteNonQueryAsync(Token);
            release = PutAsync(owner, AccountSystem.NewUsername());
            await WaitForAsync("relation = 'platform.outbox_events'::regclass AND pid IN (SELECT pid FROM pg_locks WHERE relation = 'identity.username_holds'::regclass)");
            take = isRegistration ? accounts.CompleteAsync(link, username: name) : PutAsync(user, name);
            if (isRegistration)
            {
                await take; // Looks first, and still finds the old owner.
            }
            else
            {
                await WaitForAsync("locktype = 'transactionid'"); // The unique index waits for the end of the owner's change.
            }

            await transaction.RollbackAsync(Token);
        }

        using var released = await release;
        using var taken = await take;

        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        await AssertTakenAsync(taken);
        Assert.Equal(0, await CountOwnersAsync(name));

        Task WaitForAsync(string condition) => EventSystem.EventuallyAsync(
            async () => await accounts.QueryAsync<long>(
                $"SELECT count(*) FROM pg_locks WHERE NOT granted AND {condition}") > 0,
            $"a transaction waits: {condition}");
    }

    [Fact]
    public async Task Two_people_who_want_to_swap_their_usernames_at_once_are_both_refused()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (first, second) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
            var (a, b) = (NameOf(await ProfileAsync(first))!, NameOf(await ProfileAsync(second))!);

            var responses = await Task.WhenAll(PutAsync(first, b), PutAsync(second, a));

            await AssertTakenAsync(responses[0]);
            await AssertTakenAsync(responses[1]);
        }
    }

    // ---------------------------------------------------------------- privacy

    [Fact]
    public async Task Names_and_email_are_neither_in_logs_nor_in_traces_nor_in_events()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var user = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var other = await accounts.SignInNewAsync();
        var (old, taken) = (NameOf(await ProfileAsync(user))!, NameOf(await ProfileAsync(other))!);
        var (name, next) = ($"Name {Cluster.NewId():N}", AccountSystem.NewUsername());

        using var named = await PatchAsync(user, JsonSerializer.Serialize(new { display_name = name }));
        using var refusedName = await PatchAsync(user, JsonSerializer.Serialize(new { display_name = name + "\u200b" }));
        using var conflict = await PutAsync(user, taken);
        using var changed = await PutAsync(user, next);
        using var tooEarly = await PutAsync(user, old);
        using var held = await PutAsync(other, old);

        Assert.Equal(HttpStatusCode.OK, named.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, refusedName.StatusCode);
        await AssertTakenAsync(conflict);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await AssertTooEarlyAsync(tooEarly, TimeSpan.FromDays(30));
        await AssertTakenAsync(held);
        string[] forbidden = [email, email.Split('@')[0], name, old, taken, next];
        Assert.Contains(accounts.Logs.Entries, entry => entry.Contains(Username, StringComparison.Ordinal));
        Assert.All(forbidden, secret => Assert.DoesNotContain(
            accounts.Logs.Entries, entry => entry.Contains(secret, StringComparison.OrdinalIgnoreCase)));
        var events = await accounts.QueryAsync<string>("SELECT string_agg(payload::text, ' ') FROM platform.outbox_events");
        Assert.All(forbidden, secret => Assert.DoesNotContain(secret, events!, StringComparison.OrdinalIgnoreCase));
    }

    private Task<HttpResponseMessage> PatchAsync(TestSession user, string body) =>
        SendAsync(HttpMethod.Patch, Me, user.AccessToken, body, "application/merge-patch+json");

    private Task<HttpResponseMessage> PutAsync(TestSession user, string username, RoleHost? api = null) =>
        SendAsync(HttpMethod.Put, Username, user, JsonSerializer.Serialize(new { username }), api);

    private Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, TestSession user, string? body = null, RoleHost? api = null) =>
        SendAsync(method, path, user.AccessToken, body, api: api);

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string? token, string? body = null, string mediaType = "application/json", RoleHost? api = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Content = body is null || method == HttpMethod.Get ? null : new StringContent(body, Encoding.UTF8, mediaType);
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return await (api ?? accounts.Api).Client.SendAsync(request, Token);
    }

    private async Task<JsonElement> ProfileAsync(TestSession user)
    {
        using var response = await SendAsync(HttpMethod.Get, Me, user);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private static string? NameOf(JsonElement profile) => profile.GetProperty("username").GetString();

    /// <summary>As if the user had done everything so many days earlier.</summary>
    private Task PassDaysAsync(TestSession user, double days) => accounts.System.ExecuteAsync(
        FormattableString.Invariant(
            $"""
            UPDATE identity.users SET username_changed_at = username_changed_at - {days} * interval '1 day' WHERE id = '{user.UserId}';
            UPDATE identity.username_holds SET held_until = held_until - {days} * interval '1 day' WHERE user_id = '{user.UserId}'
            """));

    private Task<long> CountOwnersAsync(string username) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM identity.users WHERE lower(username::text) = lower('{username}')");

    /// <summary>What each EVT-003 of the user says has changed, in the order in which they were written.</summary>
    private async Task<string[]> EventsAsync(TestSession user) =>
        (await accounts.QueryAsync<string[]>(
            $"""
            SELECT coalesce(array_agg((SELECT string_agg(name, ',') FROM jsonb_array_elements_text(payload->'changed') AS name) ORDER BY id), ARRAY[]::text[])
              FROM platform.outbox_events
             WHERE aggregate_id = '{user.UserId}' AND type = 'chatcore.identity.user.profile_updated.v1'
            """))!;

    private static async Task AssertTakenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(
            "username.taken", (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString());
    }

    private static async Task AssertTooEarlyAsync(HttpResponseMessage response, TimeSpan expectedWait)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal("username.changed_recently", problem.GetProperty("code").GetString());
        Assert.InRange(
            problem.GetProperty("retry_after_seconds").GetInt32(), expectedWait.TotalSeconds - 60, expectedWait.TotalSeconds);
    }
}
