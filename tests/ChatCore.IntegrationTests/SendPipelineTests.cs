using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Results;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0301: the extension points of the send pipeline (extensibility §2.1, §2.2).</summary>
public sealed class SendPipelineTests(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task New_message_type_needs_only_a_handler()
    {
        // QS-015: the type is unknown to the module and is added from outside.
        await using var api = cluster.Start(
            "api", services => services.AddSingleton<IMessageTypeHandler, PollHandler>());
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        using var response = await SendAsync(api, alice, conversation, "poll", new[] { new { type = "poll", question = "Lunch?" } });
        using var invalid = await SendAsync(api, alice, conversation, "poll", new[] { new { type = "poll" } });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var message = (await bobSocket.ReceiveAsync()).GetProperty("data").GetProperty("message");
        Assert.Equal("poll", message.GetProperty("type").GetString());
        Assert.Equal("Lunch?", message.GetProperty("content")[0].GetProperty("question").GetString());
        Assert.Equal("📊 Lunch?", message.GetProperty("fallback").GetString());
    }

    [Fact]
    public async Task Type_reserved_for_the_system_cannot_be_sent_by_a_user()
    {
        await using var api = cluster.Start(
            "api", services => services.AddSingleton<IMessageTypeHandler, SystemOnlyHandler>());
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);

        using var response = await SendAsync(api, alice, conversation, "system.test", Array.Empty<object>());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await cluster.LastSeqAsync(conversation));
    }

    [Fact]
    public async Task Before_persist_hooks_run_in_order_outside_the_transaction_and_can_change_the_draft()
    {
        var hook = new BeforeHook();
        await using var api = cluster.Start("api", services => services.AddSingleton<IBeforePersistHook>(hook));
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        var otherSendDuringHook = HttpStatusCode.Unused;
        hook.Action = async draft =>
        {
            // The hook of Alice's message is running. If it ran inside her transaction, the row lock would hold up
            // Bob's message, which goes through another api without the hook.
            using var other = await cluster.SendAsync(bob, conversation, "meanwhile").WaitAsync(TimeSpan.FromMilliseconds(900));
            otherSendDuringHook = other.StatusCode;
            return draft with { Fallback = "changed: " + draft.Fallback };
        };

        using var response = await SendTextAsync(api, alice, conversation, "hello");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.Created, otherSendDuringHook);
        var sent = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(2, sent.GetProperty("seq").GetInt64());
        // It ran after the hook of the core that builds the fallback.
        Assert.Equal("changed: hello", sent.GetProperty("fallback").GetString());
    }

    [Fact]
    public async Task Before_persist_hook_can_reject_and_nothing_is_stored()
    {
        var hook = new BeforeHook
        {
            Action = _ => Task.FromResult<Result<MessageDraft>>(
                new Failure(FailureKind.RuleViolation, "message.test_rule", "Not today")),
        };
        await using var api = cluster.Start("api", services => services.AddSingleton<IBeforePersistHook>(hook));
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);

        using var response = await SendTextAsync(api, alice, conversation, "hello");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal("message.test_rule", problem.GetProperty("code").GetString());
        Assert.Equal(0, await cluster.LastSeqAsync(conversation));
    }

    [Fact]
    public async Task Hook_that_hangs_fails_the_request_with_a_retryable_503_and_is_not_skipped()
    {
        var hook = new BeforeHook
        {
            Action = async draft =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30)); // Ignores the token on purpose.
                return draft;
            },
        };
        await using var api = cluster.Start(
            "api",
            services => services.AddSingleton<IBeforePersistHook>(hook),
            ("Messaging:HookTimeoutMilliseconds", "200"));
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);

        using var response = await SendTextAsync(api, alice, conversation, "hello");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal(0, await cluster.LastSeqAsync(conversation));
    }

    [Fact]
    public async Task After_persist_hook_sees_the_committed_message_and_its_failure_does_not_stop_delivery()
    {
        var hook = new AfterHook(cluster);
        await using var api = cluster.Start("api", services => services.AddSingleton<IAfterPersistHook>(hook));
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        using var first = await SendTextAsync(api, alice, conversation, "1");
        using var second = await SendTextAsync(api, alice, conversation, "2");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal([1, 2], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(bobSocket, 2));
        await EventSystem.EventuallyAsync(() => Task.FromResult(hook.Stored.Count == 2), "the hook ran for both");
        Assert.All(hook.Stored, Assert.True);
    }

    [Fact]
    public async Task Before_deliver_hook_decides_who_receives_the_frame()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        await using var api = cluster.Start(
            "api", services => services.AddSingleton<IBeforeDeliverHook>(new Without(carol.Id)));
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id, carol.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var carolSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);

        using var response = await SendTextAsync(api, alice, conversation, "x");

        Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(bobSocket, 1));
        Assert.Empty(await carolSocket.DrainAsync());
    }

    [Fact] // ADR-0005 §6
    public async Task Delivered_message_is_marked_as_fanned_out()
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        using var response = await cluster.SendAsync(alice, conversation, "x");
        var valkey = cluster.Api.Services.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>().GetDatabase();

        await EventSystem.EventuallyAsync(
            () => valkey.KeyExistsAsync($"fanout:done:{conversation}:1"), "the mark exists");

        Assert.InRange((await valkey.KeyTimeToLiveAsync($"fanout:done:{conversation}:1"))!.Value.TotalSeconds, 1, 60);
    }

    [Fact]
    public async Task Mentions_and_metadata_are_stored_and_returned()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);

        using var response = await cluster.SendBodyAsync(alice, conversation, new
        {
            client_msg_id = Cluster.NewId(),
            type = "text",
            content = new[] { new { type = "text", text = "@bob hi", mentions = new[] { new { user_id = bob.Id, start = 0, length = 4 } } } },
            metadata = new { source = "test", nested = new { a = 1 } },
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var message = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(bob.Id, message.GetProperty("content")[0].GetProperty("mentions")[0].GetProperty("user_id").GetGuid());
        Assert.Equal(1, message.GetProperty("metadata").GetProperty("nested").GetProperty("a").GetInt32());
    }

    [Theory]
    [InlineData(16, HttpStatusCode.Created)]
    [InlineData(17, HttpStatusCode.BadRequest)]
    public async Task Metadata_that_is_accepted_can_also_be_delivered_however_deep_it_is(int depth, HttpStatusCode expected)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        var metadata = string.Concat(Enumerable.Repeat("{\"a\":", depth)) + "1" + new string('}', depth);

        using var response = await SendJsonAsync(alice, conversation, $"\"metadata\":{metadata}");

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Created)
        {
            Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(bobSocket, 1));
        }
    }

    [Fact]
    public async Task Unknown_field_in_a_block_is_ignored_whatever_its_value_is()
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        using var content = new StringContent(
            $$"""{"client_msg_id":"{{Cluster.NewId()}}","type":"text","content":[{"type":"text","text":"hi","confidence":1e-7,"x":"\u0000"}]}""",
            System.Text.Encoding.UTF8,
            "application/json");

        using var response = await cluster.SendContentAsync(alice, conversation, content);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resend_of_a_stored_message_is_answered_even_when_a_hook_refuses_it_now(bool hangs)
    {
        var hook = new BeforeHook
        {
            Action = async _ =>
            {
                await Task.Delay(hangs ? 30_000 : 0);
                return new Failure(FailureKind.RuleViolation, "message.test_rule", "Not any more");
            },
        };
        await using var strict = cluster.Start(
            "api",
            services => services.AddSingleton<IBeforePersistHook>(hook),
            ("Messaging:HookTimeoutMilliseconds", "200"));
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        var clientMsgId = Cluster.NewId();
        using var first = await cluster.SendAsync(alice, conversation, "x", clientMsgId);

        using var second = await cluster.SendContentAsync(
            alice, conversation, Cluster.TextBody("x", clientMsgId), strict);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(
            (await FLOW_F02_SendAcrossGateways.ReadAsync(first)).GetRawText(),
            (await FLOW_F02_SendAcrossGateways.ReadAsync(second)).GetRawText());
    }

    [Fact]
    public async Task Slow_after_persist_hook_does_not_delay_realtime_delivery()
    {
        await using var api = cluster.Start("api", services => services.AddSingleton<IAfterPersistHook, HangingHook>());
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        for (var message = 0; message < 5; message++)
        {
            (await SendTextAsync(api, alice, conversation, "x")).Dispose();
        }

        Assert.Equal([1, 2, 3, 4, 5], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(bobSocket, 5));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData("fallback", HttpStatusCode.Created)]
    [InlineData("metadata", HttpStatusCode.BadRequest)]
    public async Task What_a_hook_adds_is_checked_like_the_input(string what, HttpStatusCode expected)
    {
        var hook = new BeforeHook
        {
            Action = draft => Task.FromResult<Result<MessageDraft>>(what == "fallback"
                ? draft with { Fallback = string.Concat(Enumerable.Repeat("😀", 1_200)) }
                : draft with { Metadata = JsonSerializer.SerializeToElement(new { a = new string('x', 5_000) }) }),
        };
        await using var api = cluster.Start("api", services => services.AddSingleton<IBeforePersistHook>(hook));
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);

        using var response = await SendTextAsync(api, alice, conversation, "x");

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("\"mentions\":[{\"user_id\":\"00000000-0000-7000-8000-000000000009\",\"start\":0,\"length\":9}]", "", "/content/0/mentions/0")]
    [InlineData("\"mentions\":[{\"user_id\":\"00000000-0000-7000-8000-000000000009\",\"start\":-1,\"length\":1}]", "", "/content/0/mentions/0")]
    [InlineData("\"mentions\":[{\"start\":0,\"length\":1}]", "", "/content/0/mentions/0")]
    [InlineData("\"mentions\":5", "", "/content/0/mentions")]
    [InlineData("\"x\":1", ",\"metadata\":[]", "/metadata")]
    [InlineData("\"x\":1", ",\"metadata\":{\"a\":\"\\u0000\"}", "/metadata")]
    [InlineData("\"x\":1", ",\"metadata\":{\"a\":1e400000}", "/metadata")]
    [InlineData("\"x\":1", ",\"metadata\":{\"a\":\"LONG\"}", "/metadata")]
    [InlineData("\"x\":1", ",\"reply_to_seq\":1", "/reply_to_seq")]
    public async Task Invalid_optional_field_returns_400_and_names_it(string inBlock, string inBody, string field)
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        var body = $$"""
            {"client_msg_id":"{{Cluster.NewId()}}","type":"text","content":[{"type":"text","text":"hello",{{inBlock}}}]{{inBody}}}
            """.Replace("LONG", new string('x', 4090), StringComparison.Ordinal);

        using var response = await cluster.SendContentAsync(
            alice, conversation, new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    private Task<HttpResponseMessage> SendJsonAsync(User sender, Guid conversation, string extraField) =>
        cluster.SendContentAsync(sender, conversation, new StringContent(
            $$"""{"client_msg_id":"{{Cluster.NewId()}}","type":"text","content":[{"type":"text","text":"x"}],{{extraField}}}""",
            System.Text.Encoding.UTF8,
            "application/json"));

    private Task<HttpResponseMessage> SendTextAsync(RoleHost api, User sender, Guid conversation, string text) =>
        cluster.SendContentAsync(sender, conversation, Cluster.TextBody(text), api);

    private Task<HttpResponseMessage> SendAsync(RoleHost api, User sender, Guid conversation, string type, object content) =>
        cluster.SendContentAsync(
            sender,
            conversation,
            System.Net.Http.Json.JsonContent.Create(new { client_msg_id = Cluster.NewId(), type, content }),
            api);

    private sealed class PollHandler : IMessageTypeHandler
    {
        public string Type => "poll";

        public PrincipalKinds AllowedCreators => PrincipalKinds.User;

        public bool IsEditable => false;

        public Result<JsonElement> Validate(JsonElement content) =>
            content.GetArrayLength() == 1 && content[0].TryGetProperty("question", out _)
                ? content
                : Failure.Invalid("/content/0/question", "required", "A poll has a question.");

        public string BuildFallback(JsonElement content) => "📊 " + content[0].GetProperty("question").GetString();
    }

    private sealed class SystemOnlyHandler : IMessageTypeHandler
    {
        public string Type => "system.test";

        public PrincipalKinds AllowedCreators => PrincipalKinds.System;

        public bool IsEditable => false;

        public Result<JsonElement> Validate(JsonElement content) => content;

        public string BuildFallback(JsonElement content) => "test";
    }

    private sealed class BeforeHook : IBeforePersistHook
    {
        public Func<MessageDraft, Task<Result<MessageDraft>>> Action { get; set; } = draft =>
            Task.FromResult<Result<MessageDraft>>(draft);

        public int Order => int.MaxValue;

        public async ValueTask<Result<MessageDraft>> OnBeforePersistAsync(
            MessageDraft draft, SendContext context, CancellationToken cancellationToken) => await Action(draft);
    }

    private sealed class HangingHook : IAfterPersistHook
    {
        public async ValueTask OnAfterPersistAsync(PersistedMessage message, CancellationToken cancellationToken) =>
            await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private sealed class AfterHook(Cluster cluster) : IAfterPersistHook
    {
        public ConcurrentQueue<bool> Stored { get; } = new();

        public async ValueTask OnAfterPersistAsync(PersistedMessage message, CancellationToken cancellationToken)
        {
            Stored.Enqueue(await cluster.LastSeqAsync(message.ConversationId) >= message.Seq);
            throw new InvalidOperationException("The test wants this hook to fail");
        }
    }

    private sealed class Without(Guid user) : IBeforeDeliverHook
    {
        public ValueTask<DeliveryPlan> OnBeforeDeliverAsync(
            PersistedMessage message, DeliveryPlan plan, CancellationToken cancellationToken) =>
            ValueTask.FromResult(plan with { Recipients = [.. plan.Recipients.Where(recipient => recipient != user)] });
    }
}
