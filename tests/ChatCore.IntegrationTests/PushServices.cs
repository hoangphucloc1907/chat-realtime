using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using ChatCore.Notification.Infrastructure;
using ChatCore.Presence.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>What arrived at a push service.</summary>
public sealed record PushRequest(
    string Address, DateTimeOffset At, HttpRequestHeaders Headers, string? Encoding, byte[] Body);

/// <summary>All push services of a test. Nothing leaves this process: it takes the place of the network.</summary>
public sealed class PushServices : HttpMessageHandler
{
    public const string Host = "push.test";
    public const string OtherHost = "other.test";
    public const string AllHosts = "push.test, other.test, *.many.test";
    public const string Contact = "mailto:admin@example.com";
    private readonly ConcurrentQueue<PushRequest> _requests = new();

    public IReadOnlyCollection<PushRequest> Requests => _requests;

    /// <summary>201 unless a test wants something else.</summary>
    public Func<PushRequest, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } =
        (_, _) => Task.FromResult(Status(HttpStatusCode.Created));

    public static HttpResponseMessage Status(HttpStatusCode status, int? retryAfter = null)
    {
        var response = new HttpResponseMessage(status);
        if (retryAfter is { } seconds)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        }

        return response;
    }

    public void AnswerWith(Func<PushRequest, HttpResponseMessage> answer) =>
        Answer = (request, _) => Task.FromResult(answer(request));

    public IReadOnlyList<PushRequest> To(PushBrowser browser) =>
        [.. _requests.Where(request => request.Address == browser.Endpoint)];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var received = new PushRequest(
            request.RequestUri!.OriginalString,
            TimeProvider.System.GetUtcNow(),
            request.Headers,
            request.Content!.Headers.ContentEncoding.SingleOrDefault(),
            await request.Content.ReadAsByteArrayAsync(cancellationToken));
        _requests.Enqueue(received);
        return await Answer(received, cancellationToken);
    }
}

/// <summary>
/// The tests about pushes share one system and run one after the other. Each starts its own worker with a clock and push
/// services of its own.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PushTests : ICollectionFixture<PushSystem>
{
    public const string Name = "Push";
}

public sealed class PushSystem(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    public ValkeyServer Valkey { get; } = new();

    public TestSystem System { get; private set; } = null!;

    public ConnectionMultiplexer Client { get; private set; } = null!;

    private RoleHost Api { get; set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await Valkey.InitializeAsync();
        System = new TestSystem(postgreSql, Valkey);
        await System.InitializeAsync();
        Api = System.Start("api", ("Push:AllowedHosts", PushServices.AllHosts));
        Client = await Valkey.ConnectAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await System.DisposeAsync();
        await Valkey.DisposeAsync();
    }

    /// <param name="services">Instead of the network.</param>
    /// <param name="clock">For the waiting of BR-020; the one of the computer when null.</param>
    /// <param name="logs">What it writes.</param>
    /// <param name="configure">Other changes.</param>
    /// <param name="settings">Win over those here: a pause of 2 s instead of 10.</param>
    public RoleHost StartWorker(
        PushServices services,
        TimeProvider? clock = null,
        ILoggerProvider? logs = null,
        Action<IServiceCollection>? configure = null,
        params (string Key, string Value)[] settings) => System.Start(
            "worker",
            registered =>
            {
                registered.AddHttpClient(WebPushProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => services);
                registered.Replace(ServiceDescriptor.Singleton(clock ?? TimeProvider.System));
                if (logs is not null)
                {
                    registered.AddSingleton(logs);
                }

                configure?.Invoke(registered);
            },
            [
                ("Push:AllowedHosts", PushServices.AllHosts),
                ("Push:CoalesceSeconds", "2"),
                // Each consumer waits for events as long as this, up to 1 s, and a worker that stops waits for each of them.
                ("Events:RetryBaseMilliseconds", "50"),
                .. settings,
            ]);

    /// <summary>A browser in which this person has turned notifications on.</summary>
    public async Task<PushBrowser> SubscribeAsync(User user, string host = PushServices.Host)
    {
        var browser = new PushBrowser(host);
        using var response = await System.CallAsync(
            HttpMethod.Post, "/v1/push/subscriptions", user, browser.Subscription, api: Api);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return browser;
    }

    /// <summary>The page was visible at this time, as the gateways note it.</summary>
    public Task SeenAsync(User user, DateTimeOffset at) =>
        new ValkeyActivityStore(Client).SaveAsync([new(user.Id, user.DeviceId, at)]);

    /// <summary>
    /// The page was visible last before everything that is sent from now on. Messages have the time of the database, which a
    /// moved clock does not change.
    /// </summary>
    public async Task LeftAsync(User user)
    {
        await Client.GetDatabase().KeyDeleteAsync($"presence:active:{user.Id}");
        await SeenAsync(user, TimeProvider.System.GetUtcNow().AddSeconds(-1));
    }

    /// <summary>The worker has handled every event, and nobody is being looked at.</summary>
    public Task SettledAsync() => EventSystem.EventuallyAsync(
        async () => await System.QueryAsync<long>("""
            SELECT (SELECT count(*) FROM platform.outbox_events e
                     WHERE type = 'chatcore.messaging.message.created.v1'
                       AND NOT EXISTS (SELECT FROM platform.processed_events p
                                        WHERE p.event_id = e.id AND p.consumer = 'notification'))
                 + (SELECT count(*) FROM notification.pending_pushes WHERE leased_until IS NOT NULL OR due_at <= now())
            """) == 0,
        "nothing is left to do now");

    public Task<long> CountAsync(PushBrowser browser) => System.CountAsync(
        $"notification.push_subscriptions WHERE endpoint = '{browser.Endpoint}'");

    /// <summary>What the browser shows, in this order.</summary>
    public static async Task<IReadOnlyList<(string Title, string Body, string Tag)>> ShownAsync(
        PushServices services, PushBrowser browser, int count, int? seconds = null)
    {
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(services.To(browser).Count >= count), $"{count} pushes have arrived", seconds);
        return Shown(services, browser);
    }

    public static IReadOnlyList<(string Title, string Body, string Tag)> Shown(PushServices services, PushBrowser browser) =>
        [.. services.To(browser).Select(request => browser.Read(request.Body)).Select(shown =>
            (shown.GetProperty("title").GetString()!, shown.GetProperty("body").GetString()!, shown.GetProperty("tag").GetString()!))];
}
