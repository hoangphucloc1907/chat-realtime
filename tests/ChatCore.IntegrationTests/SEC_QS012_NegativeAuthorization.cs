using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>
/// NFR-021, QS-012 (STORY-1208): nobody gets at what belongs to others. The list of endpoints comes from openapi.yaml, so an
/// endpoint that is built without a case here makes <see cref="Every_endpoint_has_a_case"/> fail.
/// </summary>
public sealed partial class SEC_QS012_NegativeAuthorization(Cluster cluster, ValkeyFixture valkey) : IClassFixture<Cluster>
{
    private const string Conversation = "/v1/conversations/{conversation_id}";

    /// <summary>
    /// Endpoints with something of a conversation in their path: the request that its owner may send, and the answer.
    /// Outsiders and former members send the same one.
    /// </summary>
    private static readonly Dictionary<string, Attempt> _inConversations = new()
    {
        [$"GET {Conversation}/messages"] = new(HttpStatusCode.OK, Query: "?after_seq=0", FormerMemberReads: true),
        [$"POST {Conversation}/messages"] = new(HttpStatusCode.Created, _ => new
        {
            client_msg_id = Cluster.NewId(),
            type = "text",
            content = new[] { new { type = "text", text = "x" } },
        }),
        [$"GET {Conversation}/changes"] = new(HttpStatusCode.OK, Query: "?after_mod_seq=0", FormerMemberReads: true),
        [$"GET {Conversation}/receipts"] = new(HttpStatusCode.OK),
        [$"GET {Conversation}/messages/{{message_id}}/receipts"] = new(HttpStatusCode.OK),
        [$"PATCH {Conversation}/me"] = new(HttpStatusCode.OK, _ => new { muted_for_seconds = 3600 }),
        [$"GET {Conversation}/members"] = new(HttpStatusCode.OK),
        [$"POST {Conversation}/members"] = new(HttpStatusCode.OK, scene => new { user_ids = new[] { scene.Somebody.Id } }),
        [$"PATCH {Conversation}/members/{{user_id}}"] = new(HttpStatusCode.OK, _ => new { role = "admin" }),
        [$"DELETE {Conversation}/members/{{user_id}}"] = new(HttpStatusCode.NoContent),
    };

    /// <summary>
    /// Endpoints about the caller, whose requests have no place for the ID of somebody else, and those for finding and
    /// reaching people, which every signed-in user may use: the answer they give, and a body that tries to name the victim
    /// all the same. The request is right otherwise, or it would be refused before the code that matters.
    /// </summary>
    private static readonly Dictionary<string, (HttpStatusCode Answer, Func<Scene, object?> Body)> _withoutObject = new()
    {
        ["GET /v1/me"] = (HttpStatusCode.OK, _ => null),
        ["PATCH /v1/me"] = (HttpStatusCode.OK, scene => new { id = scene.Owner.Id, user_id = scene.Owner.Id, display_name = "Mine" }),
        ["PUT /v1/me/username"] =
            (HttpStatusCode.OK, scene => new { user_id = scene.Owner.Id, username = $"u{Cluster.NewId():N}"[..32] }),
        ["GET /v1/me/sessions"] = (HttpStatusCode.OK, _ => null),
        ["POST /v1/attachments"] = (HttpStatusCode.Created, scene => new
        {
            uploader_id = scene.Owner.Id,
            name = "a.txt",
            size_bytes = 1,
            mime = "text/plain",
            purpose = "message",
        }),
        // Only files that the caller may read are in the answer, so naming others gives an empty one.
        ["POST /v1/attachments/links"] =
            (HttpStatusCode.OK, _ => new { items = new[] { new { attachment_id = Cluster.NewId() } } }),
        ["GET /v1/sync/inbox"] = (HttpStatusCode.OK, _ => null),
        ["GET /v1/users/lookup"] = (HttpStatusCode.OK, _ => null),
        ["POST /v1/conversations/direct"] = (HttpStatusCode.Created, scene => new { user_id = scene.Owner.Id }),
        ["POST /v1/conversations/groups"] =
            (HttpStatusCode.Created, scene => new { title = "Mine", member_ids = new[] { scene.Owner.Id } }),
    };

    /// <summary>What needs more than one request to be proven, and the test that does it.</summary>
    private static readonly Dictionary<string, string> _elsewhere = new()
    {
        ["DELETE /v1/me/sessions/{session_id}"] =
            nameof(AT_FR008_RemoteSignOut.A_session_of_somebody_else_answers_like_one_that_does_not_exist),
        ["POST /v1/me/sessions/revoke-others"] =
            nameof(AT_FR008_RemoteSignOut.All_others_end_and_neither_the_current_one_nor_other_people_do),
        ["GET /v1/attachments/{attachment_id}"] = nameof(AT_FR044_Attachments.INV31_only_who_can_read_the_message_gets_its_file),
        ["GET /v1/attachments/{attachment_id}/download"] =
            nameof(AT_FR044_Attachments.INV31_only_who_can_read_the_message_gets_its_file),
        ["POST /v1/attachments/{attachment_id}/complete"] =
            nameof(AT_FR043_Uploads.Upload_of_somebody_else_looks_like_one_that_does_not_exist),
        [$"POST {Conversation}/read"] =
            nameof(AT_FR071_ReadState.Report_of_an_outsider_changes_nothing_and_looks_like_one_about_nothing),
        ["GET /v1/push/vapid-public-key"] =
            nameof(AT_FR080_PushSubscriptions.Browser_gets_the_key_and_stores_its_subscription_for_this_person_and_device),
        ["POST /v1/push/subscriptions"] =
            nameof(AT_FR080_PushSubscriptions.Browser_that_somebody_else_signs_in_to_belongs_to_them_alone),
        ["DELETE /v1/push/subscriptions/{subscription_id}"] =
            nameof(AT_FR080_PushSubscriptions.Turning_it_off_deletes_only_the_own_one),
        ["POST /v1/realtime/tickets"] = nameof(Ticket_belongs_to_the_caller_whoever_the_body_names),
        ["POST /v1/auth/password/change"] = nameof(SEC_QS012_OtherPeoplesPasswords.Change_concerns_only_the_caller),
    };

    /// <summary>Built, and used by people who are not signed in. Everything else needs an access token.</summary>
    private static readonly Dictionary<string, string> _withoutToken = new()
    {
        ["POST /v1/auth/register"] = "The person has no account yet",
        ["POST /v1/auth/verify-email"] = "The token of the link is the proof",
        ["POST /v1/auth/verify-email/check"] = "The token of the link is the proof",
        ["POST /v1/auth/login"] = "The password is the proof",
        ["POST /v1/auth/refresh"] = "The refresh cookie is the proof",
        ["POST /v1/auth/logout"] = "Also with an expired access token, or with the cookie alone (FR-004)",
        ["POST /v1/auth/password/forgot"] = "The person cannot sign in",
        ["POST /v1/auth/password/reset"] = "The token of the link is the proof",
        ["POST /v1/auth/password/reset/check"] = "The token of the link is the proof",
    };

    /// <summary>In the contract, but not built: not covered. Building one moves it into one of the lists above.</summary>
    private static readonly string[] _notBuilt =
    [
        "POST /v1/me/data-exports",
        "GET /v1/me/data-exports/{request_id}",
        "POST /v1/me/deletion",
        "DELETE /v1/me/deletion",
        "GET /v1/me/blocks",
        "PUT /v1/me/blocks/{user_id}",
        "DELETE /v1/me/blocks/{user_id}",
        "GET /v1/conversations/{conversation_id}",
        "PATCH /v1/conversations/{conversation_id}",
        "POST /v1/conversations/{conversation_id}/request",
        "GET /v1/conversations/{conversation_id}/messages/{message_id}",
        "PATCH /v1/conversations/{conversation_id}/messages/{message_id}",
        "POST /v1/conversations/{conversation_id}/messages/{message_id}/recall",
        "GET /v1/conversations/{conversation_id}/messages/{message_id}/reactions",
        "PUT /v1/conversations/{conversation_id}/messages/{message_id}/reactions/{emoji}",
        "DELETE /v1/conversations/{conversation_id}/messages/{message_id}/reactions/{emoji}",
        "POST /v1/reports",
        "POST /v1/admin/auth/setup/check",
        "POST /v1/admin/auth/setup",
        "POST /v1/admin/auth/setup/confirm",
        "POST /v1/admin/auth/login",
        "POST /v1/admin/auth/login/mfa",
        "POST /v1/admin/auth/verify",
        "POST /v1/admin/auth/refresh",
        "POST /v1/admin/auth/logout",
        "GET /v1/admin/reports",
        "GET /v1/admin/reports/{report_id}",
        "GET /v1/admin/reports/{report_id}/context",
        "GET /v1/admin/reports/{report_id}/pictures/{attachment_id}",
        "POST /v1/admin/reports/resolve",
        "POST /v1/admin/reports/reopen",
        "POST /v1/admin/users/{user_id}/lock",
        "POST /v1/admin/users/{user_id}/unlock",
        "GET /v1/search/messages",
    ];

    public static TheoryData<string> WithToken => [.. Built.Except(_withoutToken.Keys)];

    public static TheoryData<string> InConversations => [.. _inConversations.Keys];

    public static TheoryData<string> WithoutObject => [.. _withoutObject.Keys];

    private static IEnumerable<string> Built => Contract.Current.Operations.Except(_notBuilt);

    [Fact]
    public void Every_endpoint_has_a_case()
    {
        var routes = cluster.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => $"{method} {Constraint().Replace(endpoint.RoutePattern.RawText!, "")}"))
            .Where(operation => operation.Contains(" /v1/", StringComparison.Ordinal))
            .ToHashSet();
        var cases = _inConversations.Keys.Concat(_withoutObject.Keys).Concat(_elsewhere.Keys).ToArray();

        // Each built endpoint is in exactly one list, and nothing else is in any.
        Assert.Empty(routes.Except(cases).Except(_withoutToken.Keys));
        Assert.Empty(cases.Concat(_withoutToken.Keys).Except(routes));
        Assert.Equal(routes.Count, cases.Length + _withoutToken.Count);
        Assert.Equal(Contract.Current.Operations.Except(routes).Order(), _notBuilt.Order());
        // The contract says the same: an endpoint does not become open by a line there that nobody notices.
        Assert.Equal(cases.Order(), routes.Where(Contract.Current.NeedsAccessToken).Order());
        // Whatever names an object in its path belongs to the first list.
        Assert.DoesNotContain(_withoutObject.Keys, operation => operation.Contains('{', StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(WithToken))]
    public async Task Without_a_valid_token_the_answer_is_401(string operation)
    {
        var (method, path) = Split(operation, _ => Cluster.NewId());
        var user = User.Create();
        var (key, now) = (cluster.SigningKey, TimeProvider.System.GetUtcNow());
        // The same token with a good session, key and time is accepted, so each one below is refused for its own reason.
        using (var control = new HttpRequestMessage(HttpMethod.Get, "/v1/me"))
        {
            control.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.CreateAccessToken(user, Cluster.NewId(), now));
            using var accepted = await cluster.Api.Client.SendAsync(control, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        var ended = Cluster.NewId();
        await using (var valkeyConnection = await valkey.ConnectAsync())
        {
            await valkeyConnection.GetDatabase().StringSetAsync($"auth:revoked:{ended}", "1", TimeSpan.FromMinutes(1));
        }

        string?[] tokens =
        [
            null,
            "nonsense",
            key.CreateAccessToken(user, Cluster.NewId(), now.AddMinutes(-10)), // Expired.
            new TestKey(key.Kid).CreateAccessToken(user, Cluster.NewId(), now), // Of another system.
            key.CreateAccessToken(user, ended, now),
        ];
        foreach (var token in tokens)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
            using var response = await cluster.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            // About the token, not about a wrong password in the body.
            Assert.Equal("unauthorized", (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString());
        }
    }

    [Theory]
    [MemberData(nameof(InConversations))]
    public async Task Outsiders_and_former_members_get_the_answer_for_something_that_does_not_exist(string operation)
    {
        var attempt = _inConversations[operation];
        var scene = await CreateSceneAsync();
        var before = await SnapshotAsync(scene.Group);
        foreach (var attacker in (User[])[scene.Outsider, scene.Former])
        {
            using var response = await SendAsync(operation, attempt, scene, attacker, scene.Group);
            if (attempt.FormerMemberReads && attacker == scene.Former)
            {
                // BR-008: the part of the history from their time, and nothing about how it goes on.
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                Assert.Contains(Scene.WhileFormerWasThere, body, StringComparison.Ordinal);
                Assert.DoesNotContain(Scene.Secret, body, StringComparison.Ordinal);
                Assert.DoesNotContain("\"head\"", body, StringComparison.Ordinal);
                continue;
            }

            using var nothing = await SendAsync(operation, attempt, scene, attacker, Cluster.NewId());
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(await WithoutTraceAsync(nothing), await WithoutTraceAsync(response));
        }

        if (operation.Contains("{user_id}", StringComparison.Ordinal)
            || operation.Contains("{message_id}", StringComparison.Ordinal))
        {
            // In a conversation of their own, with the ID of somebody or something in another one.
            using var mixed = await SendAsync(operation, attempt, scene, scene.Outsider, scene.GroupOfOutsider);
            Assert.Equal(HttpStatusCode.NotFound, mixed.StatusCode);
        }

        Assert.Equal(before, await SnapshotAsync(scene.Group));
        // The same request is right when its owner sends it, or the test would prove nothing.
        using var allowed = await SendAsync(operation, attempt, scene, scene.Owner, scene.Group);
        Assert.Equal(attempt.Allowed, allowed.StatusCode);
    }

    [Theory]
    [MemberData(nameof(WithoutObject))]
    public async Task Naming_somebody_else_changes_nothing_of_theirs_and_shows_nothing_private(string operation)
    {
        var scene = await CreateSceneAsync();
        var (account, group) = (await AccountAsync(scene.Owner), await SnapshotAsync(scene.Group));
        var (method, path) = Split(operation, _ => throw new InvalidOperationException("No object is named in the path."));
        var query = operation == "GET /v1/users/lookup" ? $"?username={scene.Owner.Username}" : $"?user_id={scene.Owner.Id}";

        using var response = await cluster.CallAsync(
            method, path + query, scene.Outsider, _withoutObject[operation].Body(scene));

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(_withoutObject[operation].Answer, response.StatusCode);
        Assert.DoesNotContain($"{scene.Owner.Id}@example.test", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain($"{scene.Group}", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Scene.Secret, body, StringComparison.Ordinal);
        Assert.Equal(account, await AccountAsync(scene.Owner));
        Assert.Equal(group, await SnapshotAsync(scene.Group));
    }

    [Fact]
    public async Task Ticket_belongs_to_the_caller_whoever_the_body_names()
    {
        var scene = await CreateSceneAsync();
        using var response = await cluster.CallAsync(
            HttpMethod.Post,
            "/v1/realtime/tickets",
            scene.Outsider,
            new { user_id = scene.Owner.Id, session_id = scene.Owner.DeviceId, device_id = scene.Owner.DeviceId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var ticket = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("ticket").GetString()!;
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, ticket);

        using var forOwner = await cluster.SendAsync(scene.Member, scene.Group, Scene.Secret);
        using var forOutsider = await cluster.SendAsync(scene.Somebody, scene.GroupOfOutsider, "for the caller");

        Assert.Equal(HttpStatusCode.Created, forOwner.StatusCode);
        var frame = await client.ReceiveAsync();
        Assert.Equal(
            scene.GroupOfOutsider,
            frame.GetProperty("data").GetProperty("message").GetProperty("conversation_id").GetGuid());
        Assert.Empty(await client.DrainAsync());
    }

    [Fact]
    public async Task Cursor_works_only_for_the_person_and_the_list_it_was_made_for()
    {
        var scene = await CreateSceneAsync();
        await cluster.CreateGroupAsync(scene.Owner, scene.Member); // So that there is a second page.
        await cluster.CreateGroupAsync(scene.Outsider, scene.Somebody);
        string List(Guid group) => $"/v1/conversations/{group}/members?limit=1";
        const string Inbox = "/v1/sync/inbox?limit=1";
        var (ofInbox, ofMembers) = (await CursorAsync(Inbox), await CursorAsync(List(scene.Group)));

        Assert.Equal(HttpStatusCode.OK, await UseAsync(scene.Owner, Inbox, ofInbox));
        Assert.Equal(HttpStatusCode.OK, await UseAsync(scene.Owner, List(scene.Group), ofMembers));
        Assert.Equal(HttpStatusCode.BadRequest, await UseAsync(scene.Outsider, Inbox, ofInbox));
        Assert.Equal(HttpStatusCode.BadRequest, await UseAsync(scene.Outsider, List(scene.GroupOfOutsider), ofMembers));
        Assert.Equal(HttpStatusCode.BadRequest, await UseAsync(scene.Owner, Inbox, ofMembers));

        async Task<string> CursorAsync(string path)
        {
            using var page = await cluster.GetAsync(scene.Owner, path);
            return (await FLOW_F02_SendAcrossGateways.ReadAsync(page)).GetProperty("next_cursor").GetString()!;
        }

        async Task<HttpStatusCode> UseAsync(User reader, string path, string cursor)
        {
            using var response = await cluster.GetAsync(reader, $"{path}&cursor={cursor}");
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task Idempotency_key_of_somebody_else_does_not_return_their_answer()
    {
        var scene = await CreateSceneAsync();
        var key = $"{Cluster.NewId()}";
        object body = new { title = Scene.Secret, member_ids = Array.Empty<Guid>() };
        using var first = await cluster.CallAsync(HttpMethod.Post, "/v1/conversations/groups", scene.Owner, body, key);

        using var second = await cluster.CallAsync(HttpMethod.Post, "/v1/conversations/groups", scene.Outsider, body, key);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.NotEqual(await IdAsync(first), await IdAsync(second));

        static async Task<Guid> IdAsync(HttpResponseMessage response) =>
            (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> SendAsync(
        string operation, Attempt attempt, Scene scene, User caller, Guid conversation)
    {
        var (method, path) = Split(operation, name => name switch
        {
            "conversation_id" => conversation,
            "user_id" => scene.Member.Id,
            "message_id" => scene.Message,
            _ => throw new InvalidOperationException($"What is {name}?"),
        });
        return cluster.CallAsync(method, path + attempt.Query, caller, attempt.Body?.Invoke(scene));
    }

    private async Task<Scene> CreateSceneAsync()
    {
        var scene = new Scene(User.Create(), User.Create(), User.Create(), User.Create(), User.Create());
        scene.Group = await cluster.CreateGroupAsync(scene.Owner, scene.Member, scene.Former);
        scene.GroupOfOutsider = await cluster.CreateGroupAsync(scene.Outsider, scene.Somebody);
        using (var sent = await cluster.SendAsync(scene.Owner, scene.Group, Scene.WhileFormerWasThere))
        {
            scene.Message = (await FLOW_F02_SendAcrossGateways.ReadAsync(sent)).GetProperty("id").GetGuid();
        }

        await cluster.RemovedAsync(scene.Owner, scene.Group, scene.Former);
        (await cluster.SendAsync(scene.Owner, scene.Group, Scene.Secret)).Dispose();
        // As after an edit, because GET …/changes shows only messages that have changed. Nothing can edit them yet.
        await PostgreSqlFixture.QueryAsync<string>(
            cluster.AdminConnectionString,
            $"UPDATE messaging.messages SET mod_seq = seq WHERE conversation_id = '{scene.Group}' RETURNING type",
            TestContext.Current.CancellationToken);
        return scene;
    }

    private Task<string?> SnapshotAsync(Guid conversation) => PostgreSqlFixture.QueryAsync<string>(
        cluster.AdminConnectionString,
        $"""
        SELECT (SELECT c::text FROM messaging.conversations c WHERE id = '{conversation}')
            || (SELECT string_agg(m::text, ' ' ORDER BY user_id) FROM messaging.conversation_members m WHERE conversation_id = '{conversation}')
            || (SELECT string_agg(m::text, ' ' ORDER BY seq) FROM messaging.messages m WHERE conversation_id = '{conversation}')
        """,
        TestContext.Current.CancellationToken);

    private Task<string?> AccountAsync(User person) => PostgreSqlFixture.QueryAsync<string>(
        cluster.AdminConnectionString,
        $"SELECT u::text FROM identity.users u WHERE id = '{person.Id}'",
        TestContext.Current.CancellationToken);

    /// <summary>Without what differs between any two requests.</summary>
    private static async Task<string> WithoutTraceAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        body.Remove("trace_id");
        body.Remove("instance");
        return body.ToJsonString();
    }

    private static (HttpMethod Method, string Path) Split(string operation, Func<string, Guid> valueOf)
    {
        var parts = operation.Split(' ');
        return (new HttpMethod(parts[0]), Parameter().Replace(parts[1], match => $"{valueOf(match.Groups[1].Value)}"));
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Parameter();

    [GeneratedRegex(@"(?<=\{\w+):\w+(?=\})")]
    private static partial Regex Constraint();

    /// <param name="Allowed">What the owner gets.</param>
    /// <param name="Body">A body that the owner may send.</param>
    /// <param name="Query">The query of the request.</param>
    /// <param name="FormerMemberReads">Whether former members see their part (BR-008).</param>
    private sealed record Attempt(
        HttpStatusCode Allowed, Func<Scene, object>? Body = null, string Query = "", bool FormerMemberReads = false);

    /// <summary>A group with two messages: one from the time of the former member, and one from afterwards.</summary>
    private sealed record Scene(User Owner, User Member, User Former, User Outsider, User Somebody)
    {
        public const string WhileFormerWasThere = "while everybody was there";
        public const string Secret = "after somebody was removed";

        public Guid Group { get; set; }

        public Guid GroupOfOutsider { get; set; }

        /// <summary>The first message, which the former member can read as well.</summary>
        public Guid Message { get; set; }
    }
}

/// <summary>The part of the suite that needs real passwords and sessions.</summary>
[Collection(nameof(AccountTests))]
public sealed class SEC_QS012_OtherPeoplesPasswords(AccountSystem accounts)
{
    [Fact]
    public async Task Change_concerns_only_the_caller()
    {
        const string NewPassword = "a new and better password";
        var (victimEmail, attackerEmail) = (await accounts.RegisterVerifiedAsync(), await accounts.RegisterVerifiedAsync());
        var victim = await TestSession.ReadAsync(await accounts.SignInAsync(victimEmail));
        var attacker = await TestSession.ReadAsync(await accounts.SignInAsync(attackerEmail));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/password/change");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", attacker.AccessToken);
        request.Content = JsonContent.Create(new
        {
            user_id = victim.UserId,
            email = victimEmail,
            session_id = victim.SessionId,
            current_password = AccountSystem.Password, // Both have the same, so it would be right for the victim as well.
            new_password = NewPassword,
        });

        using var response = await accounts.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await accounts.AssertPasswordAsync(attackerEmail, NewPassword, AccountSystem.Password);
        await accounts.AssertPasswordAsync(victimEmail, AccountSystem.Password, NewPassword);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(victim.AccessToken));
    }
}

internal static class AccessTokens
{
    /// <summary>An access token as the api makes them (ADR-0013), for a session that nobody has opened.</summary>
    public static string CreateAccessToken(this TestKey key, User user, Guid session, DateTimeOffset issuedAt)
    {
        var issued = issuedAt.ToUnixTimeSeconds();
        var header = Encode(new { alg = "ES256", kid = key.Kid, typ = "at+jwt" });
        var payload = Encode(new
        {
            iss = TestSystem.TokenIssuer,
            aud = TestSystem.TokenAudience,
            sub = user.Id,
            sid = session,
            did = user.DeviceId,
            wid = TestSystem.WorkspaceId,
            amr = (string[])["pwd"],
            iat = issued,
            nbf = issued,
            exp = issued + 300,
        });
        var signature = key.Key.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256);
        return $"{header}.{payload}.{Base64Url.EncodeToString(signature)}";

        static string Encode(object part) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(part));
    }
}
