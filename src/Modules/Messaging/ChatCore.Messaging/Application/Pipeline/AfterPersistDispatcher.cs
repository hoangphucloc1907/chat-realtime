using System.Diagnostics;
using System.Threading.Channels;
using ChatCore.Messaging.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Runs the after_persist hooks for every stored message. Outside of the request, so the sender does not wait and a
/// sender that disconnects does not cancel the delivery to the others (CG-31). Every hook has a queue and a loop of its
/// own: a slow one falls behind alone. The queues are bounded; what does not fit is dropped and counted, and clients find
/// such messages by seq.
/// </summary>
internal sealed partial class AfterPersistDispatcher : BackgroundService
{
    private const int QueueLength = 10_000;
    private static readonly TimeSpan _hookTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _drainTimeout = TimeSpan.FromSeconds(10);
    private readonly HookQueue[] _queues;
    private readonly MessagingMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly ILogger<AfterPersistDispatcher> _logger;

    public AfterPersistDispatcher(
        IEnumerable<IAfterPersistHook> hooks,
        MessagingMetrics metrics,
        TimeProvider time,
        ILogger<AfterPersistDispatcher> logger)
    {
        _queues = [.. hooks.Select(hook => new HookQueue(
            hook,
            hook.GetType().Name,
            Channel.CreateBounded<Item>(new BoundedChannelOptions(QueueLength) { SingleReader = true })))];
        _metrics = metrics;
        _time = time;
        _logger = logger;
    }

    /// <summary>Returns at once; never fails the request of the sender.</summary>
    public void Enqueue(PersistedMessage message)
    {
        var item = new Item(message, Activity.Current?.Context ?? default);
        foreach (var queue in _queues)
        {
            if (!queue.Items.Writer.TryWrite(item))
            {
                _metrics.CountDropped(queue.Name, "queue_full");
            }
        }
    }

    /// <summary>
    /// The web server has stopped by now, so the queues only get shorter. Their messages are acknowledged already, and the
    /// recipients would not learn of them before the next message.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var queue in _queues)
        {
            queue.Items.Writer.TryComplete();
        }

        if (ExecuteTask is { } running)
        {
            await Task.WhenAny(running, Task.Delay(_drainTimeout, _time, cancellationToken));
        }

        await base.StopAsync(cancellationToken);
        foreach (var queue in _queues)
        {
            while (queue.Items.Reader.TryRead(out _))
            {
                _metrics.CountDropped(queue.Name, "shutdown");
            }
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(_queues.Select(queue => RunAsync(queue, stoppingToken)));

    private async Task RunAsync(HookQueue queue, CancellationToken stoppingToken)
    {
        await foreach (var item in queue.Items.Reader.ReadAllAsync(stoppingToken))
        {
            await RunAsync(queue, item, stoppingToken);
        }
    }

    private async Task RunAsync(HookQueue queue, Item item, CancellationToken stoppingToken)
    {
        using var activity = MessagingMetrics.Activities.StartActivity(queue.Name, ActivityKind.Internal, item.Trace);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(_hookTimeout);
        try
        {
            await queue.Hook.OnAfterPersistAsync(item.Message, deadline.Token).AsTask()
                .WaitAsync(_hookTimeout, _time, stoppingToken);
        }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27): one failure must not stop the next message.
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            _metrics.CountDropped(queue.Name, "error");
            LogFailed(_logger, queue.Name, item.Message.ConversationId, exception);
        }
    }

    [LoggerMessage(LogLevel.Warning, "The after_persist hook {Hook} failed in conversation {ConversationId}")]
    private static partial void LogFailed(ILogger logger, string hook, Guid conversationId, Exception exception);

    private sealed record Item(PersistedMessage Message, ActivityContext Trace);

    private sealed record HookQueue(IAfterPersistHook Hook, string Name, Channel<Item> Items);
}
