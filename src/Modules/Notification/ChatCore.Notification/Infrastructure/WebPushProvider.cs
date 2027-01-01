using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using ChatCore.Notification.Application;
using ChatCore.Notification.Application.Ports;
using ChatCore.Notification.Domain;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;

namespace ChatCore.Notification.Infrastructure;

/// <summary>
/// Web Push (RFC 8030) with encryption (RFC 8291) and our key (RFC 8292), all three from Lib.Net.Http.WebPush. Each push
/// service has its own limit and its own circuit breaker, so one that is slow or broken does not hold up the others
/// (FM-06).
/// </summary>
internal sealed partial class WebPushProvider(
    IHttpClientFactory clients,
    PushHosts hosts,
    VapidSignatures signatures,
    NotificationMetrics metrics,
    TimeProvider time,
    ILogger<WebPushProvider> logger) : IPushProvider
{
    public const string HttpClientName = "web-push";

    /// <summary>ASSUMPTION: push services answer within a few 100 ms.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Requests to one push service at once. With 200 ms for each (ASSUMPTION) 500 a second.</summary>
    public const int MaxAtOnce = 100;

    private readonly ConcurrentDictionary<string, Service> _services = new(StringComparer.Ordinal);

    public async Task<PushResult> SendAsync(
        PushAddress address, PushContent content, CancellationToken cancellationToken)
    {
        // Once more, because the list may have changed since the address was stored (TH-17).
        if (hosts.FindService(address.Endpoint) is not { } name)
        {
            return new PushResult(PushOutcome.NotAllowed);
        }

        var service = _services.GetOrAdd(name, Create);
        if (!await service.Slots.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return new PushResult(PushOutcome.Busy);
        }

        try
        {
            var answer = await service.Breaker.ExecuteAsync(
                static async (it, token) => await it.Provider.RequestAsync(it.Address, it.Content, token),
                (Provider: this, Address: address, Content: content),
                cancellationToken);
            return answer.Result;
        }
        catch (BrokenCircuitException broken)
        {
            return new PushResult(PushOutcome.Busy, broken.RetryAfter);
        }
        finally
        {
            service.Slots.Release();
        }
    }

    private async Task<Answer> RequestAsync(
        PushAddress address, PushContent content, CancellationToken cancellationToken)
    {
        var subscription = new PushSubscription { Endpoint = address.Endpoint };
        subscription.SetKey(PushEncryptionKeyName.P256DH, address.P256dh);
        subscription.SetKey(PushEncryptionKeyName.Auth, address.Auth);
        using var body = new ByteArrayContent(content.Payload);
        var message = new PushMessage(body)
        {
            Topic = content.Topic,
            TimeToLive = (int)Math.Ceiling(content.Lifetime.TotalSeconds),
            // Somebody has written: also to a phone that saves energy.
            Urgency = PushMessageUrgency.High,
        };
        try
        {
            using var client = clients.CreateClient(HttpClientName);
            var push = new PushServiceClient(client)
            {
                // It would wait as long as the push service wants, inside this request.
                AutoRetryAfter = false,
            };
            await push.RequestPushMessageDeliveryAsync(
                subscription, message, signatures.For(address.Endpoint), cancellationToken);
            return new Answer(new PushResult(PushOutcome.Sent));
        }
        catch (PushServiceClientException refused)
        {
            var result = new PushResult(Classify(refused.StatusCode), ReadRetryAfter(refused));
            return new Answer(result, result.Outcome is PushOutcome.Failed or PushOutcome.RateLimited);
        }
        catch (HttpRequestException exception)
        {
            // Anybody can store a name below *.example.com that does not exist. That says nothing about the service.
            return new Answer(
                new PushResult(PushOutcome.Failed), exception.HttpRequestError is not HttpRequestError.NameResolutionError);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Answer(new PushResult(PushOutcome.Failed), IsServiceFailing: true);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            // Keys that encrypt nothing. They were checked when they were stored, so this should not happen.
            return new Answer(new PushResult(PushOutcome.Rejected));
        }
    }

    private static PushOutcome Classify(HttpStatusCode status) => status switch
    {
        HttpStatusCode.NotFound or HttpStatusCode.Gone => PushOutcome.Gone,
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => PushOutcome.Unauthorized,
        HttpStatusCode.TooManyRequests => PushOutcome.RateLimited,
        HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError => PushOutcome.Failed,
        // RFC 8030: 201. Other codes of success that a push service may use.
        >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices => PushOutcome.Sent,
        _ => PushOutcome.Rejected,
    };

    private TimeSpan? ReadRetryAfter(PushServiceClientException refused)
    {
        var asked = refused.Headers?.RetryAfter;
        var wait = asked?.Delta ?? (asked?.Date - time.GetUtcNow());
        return wait > TimeSpan.Zero ? wait : null;
    }

    private Service Create(string name) => new(
        new SemaphoreSlim(MaxAtOnce),
        new ResiliencePipelineBuilder<Answer> { TimeProvider = time }
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<Answer>
            {
                ShouldHandle = new PredicateBuilder<Answer>().HandleResult(answer => answer.IsServiceFailing),
                FailureRatio = 0.5,
                MinimumThroughput = 10,
                SamplingDuration = TimeSpan.FromSeconds(30),
                BreakDuration = TimeSpan.FromSeconds(15),
                OnOpened = _ =>
                {
                    metrics.SetCircuit(name, isOpen: true);
                    LogOpened(logger, name);
                    return default;
                },
                OnClosed = _ =>
                {
                    metrics.SetCircuit(name, isOpen: false);
                    LogClosed(logger, name);
                    return default;
                },
            })
            .Build());

    /// <param name="Result">For the person.</param>
    /// <param name="IsServiceFailing">Counts for the circuit breaker, which concerns everybody.</param>
    private readonly record struct Answer(PushResult Result, bool IsServiceFailing = false);

    private sealed record Service(SemaphoreSlim Slots, ResiliencePipeline<Answer> Breaker);

    // The name is the entry of Push__AllowedHosts, never an address.
    [LoggerMessage(LogLevel.Warning, "The push service {PushService} fails most of the time; nothing is sent there for a while")]
    private static partial void LogOpened(ILogger logger, string pushService);

    [LoggerMessage(LogLevel.Information, "The push service {PushService} works again")]
    private static partial void LogClosed(ILogger logger, string pushService);
}

/// <summary>
/// Signs for each push service once in some hours (RFC 8292: at most 24 h), because push services count requests with many
/// different signatures against the sender.
/// </summary>
internal sealed class VapidSignatures : IVapidTokenCache, IDisposable
{
    private const int MaxKept = 1_000;
    private static readonly TimeSpan _margin = TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new();
    private readonly VapidAuthentication _authentication;
    private readonly TimeProvider _time;
    private readonly Lock _signing = new();

    public VapidSignatures(VapidKeyPair keys, string subject, TimeProvider time)
    {
        _time = time;
        _authentication = new VapidAuthentication(keys.PublicKey, keys.PrivateKey) { Subject = subject, TokenCache = this };
    }

    /// <summary>With a token for the host of this address, which the library then finds in this cache.</summary>
    public VapidAuthentication For(string endpoint)
    {
        var audience = "https://" + new Uri(endpoint).Host;
        if (Get(audience) is null)
        {
            // The key signs for one at a time: the library shares it between threads.
            lock (_signing)
            {
                _ = _authentication.GetVapidSchemeAuthenticationHeaderValueParameter(audience);
            }
        }

        return _authentication;
    }

    public string? Get(string audience) =>
        _tokens.TryGetValue(audience, out var kept) && kept.Expires - _margin > _time.GetUtcNow() ? kept.Token : null;

    public void Put(string audience, DateTimeOffset expiration, string token)
    {
        // One service can have many hosts, and clients name them.
        if (_tokens.Count >= MaxKept)
        {
            _tokens.Clear();
        }

        _tokens[audience] = (token, expiration);
    }

    public void Dispose() => _authentication.Dispose();
}

/// <summary>Takes what a push service says only from the status and the headers: nobody reads a body, however long it is.</summary>
internal sealed class WithoutBody : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Version = HttpVersion.Version20;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        var response = await base.SendAsync(request, cancellationToken);
        response.Content.Dispose();
        response.Content = new ByteArrayContent([]);
        return response;
    }
}
