using System.Net;
using ChatCore.Platform.RateLimiting;

namespace ChatCore.IntegrationTests;

/// <summary>The contract of the port RateLimiter: every adapter passes the same tests (extensibility §1).</summary>
public abstract class RateLimiterContract
{
    private protected static CancellationToken Token => TestContext.Current.CancellationToken;

    private protected static readonly RateLimitOptions Options = new()
    {
        // So slow that nothing refills during a test.
        SendPerUser = new RateLimit { Permits = 20, Seconds = 86_400 },
        SendPerConversation = new RateLimit { Permits = 30, Seconds = 86_400 },
        // One token every 100 ms.
        SignInPerAccount = new RateLimit { Permits = 10, Seconds = 1 },
    };

    private protected abstract Task<RateLimitDecision> AcquireAsync(params RateLimitKey[] keys);

    private protected abstract Task ReturnAsync(RateLimitKey key);

    [Fact]
    public async Task Allows_exactly_the_limit_and_says_how_long_to_wait()
    {
        var key = RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId());
        for (var request = 0; request < 20; request++)
        {
            Assert.True((await AcquireAsync(key)).IsAllowed);
        }

        var rejected = await AcquireAsync(key);

        Assert.Equal(RateLimitScope.SendPerUser, rejected.RejectedBy);
        // 86,400 s for 20 tokens is one every 4,320 s.
        Assert.InRange(rejected.RetryAfter.TotalSeconds, 4_300, 4_320);
        Assert.True((await AcquireAsync(RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId()))).IsAllowed);
    }

    [Fact]
    public async Task Concurrent_requests_never_get_more_than_the_limit()
    {
        for (var round = 0; round < 20; round++)
        {
            var key = RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId());

            var decisions = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => AcquireAsync(key))));

            Assert.Equal(20, decisions.Count(decision => decision.IsAllowed));
        }
    }

    [Fact]
    public async Task Waiting_as_long_as_told_is_enough()
    {
        var key = RateLimitKey.ForAccount(RateLimitScope.SignInPerAccount, $"{Cluster.NewId()}@example.org");
        for (var round = 0; round < 5; round++)
        {
            var decision = await AcquireAsync(key);
            for (var request = 0; request < 1_000 && decision.IsAllowed; request++)
            {
                decision = await AcquireAsync(key);
            }

            Assert.InRange(decision.RetryAfter.TotalMilliseconds, 1, 100);
            await Task.Delay(decision.RetryAfter + TimeSpan.FromMilliseconds(15), Token);
            Assert.True((await AcquireAsync(key)).IsAllowed);
        }
    }

    [Fact]
    public async Task Request_rejected_by_one_bucket_takes_nothing_from_the_others()
    {
        var conversation = RateLimitKey.For(RateLimitScope.SendPerConversation, Cluster.NewId());
        var user = RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId());
        for (var request = 0; request < 50; request++)
        {
            var decision = await AcquireAsync(user, conversation);
            Assert.Equal(request < 20 ? null : RateLimitScope.SendPerUser, decision.RejectedBy);
        }

        // 20 of 30 are used, not 50.
        Assert.Equal(10, await CountAllowedAsync(conversation));
    }

    [Fact]
    public async Task Returned_token_can_be_used_again_but_never_exceeds_the_limit()
    {
        var key = RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId());
        await ReturnAsync(key); // Of a bucket nobody has used.
        for (var request = 0; request < 20; request++)
        {
            Assert.True((await AcquireAsync(key)).IsAllowed);
        }

        await ReturnAsync(key);

        Assert.True((await AcquireAsync(key)).IsAllowed);
        Assert.False((await AcquireAsync(key)).IsAllowed);
        for (var request = 0; request < 50; request++)
        {
            await ReturnAsync(key);
        }

        Assert.Equal(20, await CountAllowedAsync(key));
    }

    private async Task<int> CountAllowedAsync(RateLimitKey key)
    {
        var allowed = 0;
        for (var request = 0; request < 100; request++)
        {
            allowed += (await AcquireAsync(key)).IsAllowed ? 1 : 0;
        }

        return allowed;
    }
}

public sealed class LocalRateLimiterTests : RateLimiterContract
{
    private readonly LocalRateLimiter _limiter = new(Options, TimeProvider.System);

    private protected override Task<RateLimitDecision> AcquireAsync(params RateLimitKey[] keys) =>
        Task.FromResult(_limiter.Acquire(keys));

    private protected override Task ReturnAsync(RateLimitKey key)
    {
        _limiter.Return(key);
        return Task.CompletedTask;
    }

    [Fact]
    public void Memory_is_bounded_however_many_clients_there_are()
    {
        for (var client = 0; client < 250_000; client++)
        {
            _limiter.Acquire([RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId())]);
        }

        Assert.InRange(_limiter.Count, 1, LocalRateLimiter.MaxBuckets);
    }
}

public sealed class ValkeyRateLimiterTests(ValkeyFixture valkey) : RateLimiterContract, IAsyncLifetime
{
    private StackExchange.Redis.ConnectionMultiplexer _connection = null!;
    private ValkeyRateLimiter _limiter = null!;

    public async ValueTask InitializeAsync()
    {
        _connection = await valkey.ConnectAsync();
        _limiter = new ValkeyRateLimiter(_connection, Options);
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private protected override Task<RateLimitDecision> AcquireAsync(params RateLimitKey[] keys) =>
        _limiter.AcquireAsync(keys);

    private protected override Task ReturnAsync(RateLimitKey key) => _limiter.ReturnAsync(key);

    [Fact]
    public async Task Bucket_disappears_when_it_would_be_full_again()
    {
        var key = RateLimitKey.ForAccount(RateLimitScope.SignInPerAccount, $"{Cluster.NewId()}@example.org");
        await AcquireAsync(key);
        var database = _connection.GetDatabase();
        var name = $"rl:sign_in_per_account:{key.Id}";

        Assert.InRange((await database.KeyTimeToLiveAsync(name))!.Value.TotalMilliseconds, 1, 1_000);
        await ReturnAsync(RateLimitKey.For(RateLimitScope.SendPerUser, Guid.Empty));
        Assert.False(await database.KeyExistsAsync($"rl:send_per_user:{Guid.Empty}")); // No key without an expiry.
    }

    [Fact]
    public async Task Bucket_from_the_future_refills_after_the_clock_of_the_server_was_set_back()
    {
        var key = RateLimitKey.ForAccount(RateLimitScope.SignInPerAccount, $"{Cluster.NewId()}@example.org");
        var database = _connection.GetDatabase();
        var future = TimeProvider.System.GetUtcNow().AddMinutes(10).ToUnixTimeMilliseconds();
        await database.HashSetAsync(
            $"rl:sign_in_per_account:{key.Id}",
            [new StackExchange.Redis.HashEntry("tokens", "0"), new StackExchange.Redis.HashEntry("at", future)]);
        var rejected = await AcquireAsync(key);
        Assert.False(rejected.IsAllowed);

        await Task.Delay(rejected.RetryAfter + TimeSpan.FromMilliseconds(15), Token);

        Assert.True((await AcquireAsync(key)).IsAllowed);
    }

    [Fact]
    public async Task Two_processes_share_one_limit()
    {
        await using var otherConnection = await valkey.ConnectAsync();
        var other = new ValkeyRateLimiter(otherConnection, Options);
        for (var round = 0; round < 10; round++)
        {
            var key = RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId());

            var decisions = await Task.WhenAll(Enumerable.Range(0, 60).Select(
                request => request % 2 == 0 ? other.AcquireAsync([key]) : _limiter.AcquireAsync([key])));

            Assert.Equal(20, decisions.Count(decision => decision.IsAllowed));
        }
    }
}

public sealed class RateLimitKeyTests
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7", true)]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7", true)]
    [InlineData("203.0.113.7", "203.0.113.8", false)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
    public void Addresses_of_one_client_share_a_bucket(string first, string second, bool same)
    {
        var (a, b) = (
            RateLimitKey.ForAddress(RateLimitScope.SignInPerAddress, IPAddress.Parse(first)),
            RateLimitKey.ForAddress(RateLimitScope.SignInPerAddress, IPAddress.Parse(second)));

        Assert.Equal(same, a == b);
    }

    [Fact]
    public void Account_is_recognised_in_any_spelling_and_not_readable_in_the_key()
    {
        var key = RateLimitKey.ForAccount(RateLimitScope.SignInPerAccount, "Someone@Example.org ");

        Assert.Equal(key, RateLimitKey.ForAccount(RateLimitScope.SignInPerAccount, "someone@example.org"));
        Assert.DoesNotContain("someone", key.Id, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Defaults_are_the_values_of_BR025()
    {
        var limits = new RateLimitOptions();

        Assert.Equal((20, 10), (limits.SendPerUser.Permits, limits.SendPerUser.Seconds));
        Assert.Equal((60, 10), (limits.SendPerConversation.Permits, limits.SendPerConversation.Seconds));
        Assert.Equal((10, 900), (limits.SignInPerAccount.Permits, limits.SignInPerAccount.Seconds));
        Assert.Equal((50, 900), (limits.SignInPerAddress.Permits, limits.SignInPerAddress.Seconds));
    }
}
