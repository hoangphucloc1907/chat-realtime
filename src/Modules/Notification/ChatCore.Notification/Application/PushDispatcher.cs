using System.Security.Cryptography;
using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Notification.Application.Ports;
using ChatCore.Notification.Domain;
using ChatCore.Platform.Json;
using ChatCore.Presence.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Notification.Application;

/// <summary>What the Service Worker shows (web/src/shared/pushPayload.ts). The words are finished here.</summary>
internal sealed record PushPayload(string Title, string Body, string Tag);

/// <summary>
/// Looks at everybody who is due, decides by BR-020 with everything read anew, and sends (flow F10). Each person is a piece
/// of work of its own: a slow push service keeps only those busy who use it, and while it has enough to do the others go on.
/// </summary>
internal sealed partial class PushDispatcher(
    IPendingPushes pending,
    IPushSubscriptionStore subscriptions,
    IPushProvider provider,
    IUnreadMessages messages,
    IPresenceQuery presence,
    INotificationProfiles profiles,
    IUserDirectory directory,
    PushRules rules,
    NotificationMetrics metrics,
    TimeProvider time,
    ILogger<PushDispatcher> logger) : BackgroundService
{
    private const int BatchSize = 100;

    /// <summary>People who are being told at once. More than all push services together take (WebPushProvider.MaxAtOnce).</summary>
    private const int MaxRunning = 1_000;

    /// <summary>Afterwards another worker may look, so everything that follows from a look ends before.</summary>
    private static readonly TimeSpan _lease = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan _leaseMargin = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _longestLook = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan _idle = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _errorPause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _busyPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _longestPause = TimeSpan.FromSeconds(30);

    /// <summary>A push service can ask for more; then nobody believes it.</summary>
    private static readonly TimeSpan _longestRetryAfter = TimeSpan.FromHours(1);
    private static readonly TimeSpan _clearInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _keep = PushRules.Lifetime * 2;
    private DateTimeOffset _nextClearing = DateTimeOffset.MinValue;
    private long _lastKeyError = long.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var running = new List<Task>();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                running.RemoveAll(task => task.IsCompleted);
                if (time.GetUtcNow() >= _nextClearing)
                {
                    await pending.ClearAsync(time.GetUtcNow() - _keep, stoppingToken);
                    _nextClearing = time.GetUtcNow() + _clearInterval;
                }

                var due = running.Count >= MaxRunning
                    ? []
                    : await pending.ClaimAsync(BatchSize, _lease, time.GetUtcNow(), stoppingToken);
                if (due.Count == 0)
                {
                    await Task.Delay(_idle, time, stoppingToken);
                    continue;
                }

                // Also when the worker stops now: what was claimed is finished and stored, or it would be pushed twice.
                running.AddRange(await LookOrGiveBackAsync(due));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The boundary of a loop (CG-27). What was claimed comes back when its lease is over.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogInterrupted(logger, exception.GetType().Name, exception.StackTrace);
                await Task.Delay(_errorPause, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        await Task.WhenAll(running);
    }

    private async Task<IReadOnlyList<Task>> LookOrGiveBackAsync(IReadOnlyList<PendingPush> due)
    {
        try
        {
            using var limit = new CancellationTokenSource(_longestLook, time);
            return await LookAsync(due, limit.Token);
        }
#pragma warning disable CA1031 // Whatever it was: nobody has been told yet, and nobody should wait for the end of the lease.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogInterrupted(logger, exception.GetType().Name, exception.StackTrace);
            using var limit = new CancellationTokenSource(_longestLook, time);
            foreach (var push in due)
            {
                // Changes nothing for those who are finished already.
                var now = time.GetUtcNow();
                await pending.FinishAsync(push, now + _errorPause, now, limit.Token);
            }

            return [];
        }
    }

    /// <summary>One question to each module for all of them (FM-08). Returns the work that is still going on.</summary>
    private async Task<IReadOnlyList<Task>> LookAsync(IReadOnlyList<PendingPush> due, CancellationToken cancellationToken)
    {
        var people = due.Select(push => push.UserId).Distinct().ToArray();
        // Before the question: whoever was visible 30 s before the answer or later has seen what was sent 30 s before now.
        var now = time.GetUtcNow();
        foreach (var push in due)
        {
            metrics.RecordQueueDelay(now - push.DueAt);
        }

        if (await FindLastVisibleAsync(people, cancellationToken) is not { } visible)
        {
            foreach (var push in due)
            {
                await pending.FinishAsync(push, now + _errorPause, now, cancellationToken);
            }

            return [];
        }

        var unread = await messages.FindAsync(
            [
                .. due.Select(push => new UnreadQuestion(
                    push.UserId,
                    push.ConversationId,
                    push.DoneSeq,
                    rules.SeenUntil(visible.TryGetValue(push.UserId, out var last) ? last.At : null, now))),
            ],
            since: now - PushRules.Lifetime,
            cancellationToken);
        var settings = await profiles.FindAsync(people, cancellationToken);
        var browsers = (await FindBrowsersAsync(people, cancellationToken)).ToLookup(browser => browser.UserId);
        var work = new List<(PendingPush Push, UnreadState State, long Newest)>();
        foreach (var push in due)
        {
            var state = unread.GetValueOrDefault((push.UserId, push.ConversationId));
            var decision = state is null || !settings.ContainsKey(push.UserId) || !browsers.Contains(push.UserId)
                ? new PushDecision(PushVerdict.Nothing)
                : PushDecision.For(
                    new PushSituation(
                        state.IsMuted,
                        visible.GetValueOrDefault(push.UserId).IsActive,
                        state.Newest?.Seq,
                        state.LastBefore,
                        state.FirstAfter,
                        push.LastPushAt),
                    rules,
                    now);
            if (decision.Verdict is PushVerdict.Send)
            {
                work.Add((push, state!, state!.Newest!.Seq));
                continue;
            }

            var isOver = decision.Verdict is PushVerdict.Nothing;
            await pending.FinishAsync(
                push with
                {
                    DoneSeq = Math.Max(push.DoneSeq, decision.DoneSeq ?? 0),
                    MissingOn = isOver ? [] : push.MissingOn,
                    Failures = isOver ? 0 : push.Failures,
                },
                decision.LookAgainAt,
                now,
                cancellationToken);
        }

        if (work.Count == 0)
        {
            return [];
        }

        var names = await FindNamesAsync(work.Select(each => (each.Push.UserId, each.State)), cancellationToken);
        return
        [
            .. work.Select(each => TellAsync(
                each.Push,
                each.State,
                settings[each.Push.UserId],
                [.. browsers[each.Push.UserId]],
                names)),
        ];
    }

    /// <summary>Null when nobody knows, because Valkey is away. Then nobody is told, and nobody is forgotten.</summary>
    private async Task<IReadOnlyDictionary<Guid, LastVisible>?> FindLastVisibleAsync(
        IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        try
        {
            return await presence.FindLastVisibleAsync(people);
        }
#pragma warning disable CA1031 // The port does not say which exceptions, and each means the same.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogInterrupted(logger, exception.GetType().Name, exception.StackTrace);
            return null;
        }
    }

    /// <summary>Without those whose session has ended, also by running out: they are deleted (EVT-004 tells only of others).</summary>
    private async Task<IReadOnlyList<SubscribedBrowser>> FindBrowsersAsync(
        IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        var found = await subscriptions.FindAsync(people, cancellationToken);
        var ended = await profiles.FindEndedSessionsAsync(
            [.. found.Select(browser => browser.SessionId).Distinct()], cancellationToken);
        if (ended.Count == 0)
        {
            return found;
        }

        await subscriptions.DeleteAsync(
            [.. found.Where(browser => ended.Contains(browser.SessionId))], cancellationToken);
        return [.. found.Where(browser => !ended.Contains(browser.SessionId))];
    }

    private async Task<IReadOnlyDictionary<Guid, DirectoryEntry>> FindNamesAsync(
        IEnumerable<(Guid UserId, UnreadState State)> work, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, DirectoryEntry>();
        foreach (var workspace in work.GroupBy(each => each.State.WorkspaceId))
        {
            var found = await directory.FindAsync(
                workspace.Key, [.. workspace.Select(each => each.State.Newest!.SenderId).Distinct()], cancellationToken);
            foreach (var (id, entry) in found)
            {
                names[id] = entry;
            }
        }

        return names;
    }

    private async Task TellAsync(
        PendingPush push,
        UnreadState state,
        NotificationProfile profile,
        IReadOnlyList<SubscribedBrowser> browsers,
        IReadOnlyDictionary<Guid, DirectoryEntry> names)
    {
        // Leaves the loop at once.
        await Task.Yield();
        // A limit of its own and not the end of the worker, which waits for it: a push that was sent has to be stored as such.
        var left = push.Lease - _leaseMargin - time.GetUtcNow();
        using var limit = new CancellationTokenSource(left > TimeSpan.Zero ? left : TimeSpan.Zero, time);
        try
        {
            await TellAsync(push, state, profile, browsers, names, limit.Token);
        }
#pragma warning disable CA1031 // The boundary of a piece of work (CG-27); it comes back when the lease is over.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogInterrupted(logger, exception.GetType().Name, exception.StackTrace);
        }
    }

    private async Task TellAsync(
        PendingPush push,
        UnreadState state,
        NotificationProfile profile,
        IReadOnlyList<SubscribedBrowser> browsers,
        IReadOnlyDictionary<Guid, DirectoryEntry> names,
        CancellationToken cancellationToken)
    {
        var message = state.Newest!;
        var startedAt = time.GetUtcNow();
        // Some have got exactly this already: only the others are missing. Something newer goes to all of them.
        var isRest = push.SentSeq == message.Seq && push.MissingOn.Count > 0;
        var targets = isRest ? [.. browsers.Where(browser => push.MissingOn.Contains(browser.Id))] : browsers;
        var content = Write(push, state, profile, names, startedAt);
        var results = await Task.WhenAll(targets.Select(async browser =>
            (Browser: browser, Result: await SendAsync(browser, content, startedAt, cancellationToken))));

        var missing = results.Where(each => IsWorthAnotherAttempt(each.Result.Outcome)).ToArray();
        var isReached = results.Any(each => each.Result.Outcome is PushOutcome.Sent);
        if (isReached && !isRest)
        {
            metrics.CountGrouped(state.Count);
        }

        var failures = isReached || missing.Length == 0 ? 0 : push.Failures + 1;
        var now = time.GetUtcNow();
        await pending.FinishAsync(
            push with
            {
                DoneSeq = missing.Length == 0 ? message.Seq : push.DoneSeq,
                LastPushAt = isReached ? startedAt : push.LastPushAt,
                SentSeq = message.Seq,
                MissingOn = [.. missing.Select(each => each.Browser.Id)],
                Failures = failures,
            },
            missing.Length == 0 ? null : now + missing.Min(each => PauseAfter(each.Result, failures)),
            now,
            cancellationToken);
        // Last: when it fails, nobody gets the same push twice for it.
        await RecordAsync(results, startedAt, cancellationToken);
    }

    private async Task<PushResult> SendAsync(
        SubscribedBrowser browser, PushContent content, DateTimeOffset now, CancellationToken cancellationToken) =>
        browser.RetryAt is { } retryAt && retryAt > now
            ? new PushResult(PushOutcome.Busy, retryAt - now)
            : await provider.SendAsync(browser.Address, content, cancellationToken);

    private static PushContent Write(
        PendingPush push,
        UnreadState state,
        NotificationProfile profile,
        IReadOnlyDictionary<Guid, DirectoryEntry> names,
        DateTimeOffset now)
    {
        var isVietnamese = profile.Locale == "vi";
        var message = state.Newest!;
        var sender = names.GetValueOrDefault(message.SenderId)?.User;
        var name = sender is { Deleted: false } ? sender.DisplayName : isVietnamese ? "Tài khoản đã xóa" : "Deleted user";
        var text = PushText.For(
            new PushSubject(
                state.IsGroup,
                state.IsGroup ? state.Title ?? "" : name,
                name,
                state.UnreadCount,
                message.Type,
                message.Content,
                message.Fallback),
            isVietnamese,
            profile.QuotesMessages);
        var payload = new PushPayload(text.Title, text.Body, push.ConversationId.ToString());
        var left = message.CreatedAt + PushRules.Lifetime - now;
        return new PushContent(
            JsonSerializer.SerializeToUtf8Bytes(payload, WireJson.Options),
            TopicOf(push.UserId, push.ConversationId),
            left > TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// 32 characters of base64url, the most that RFC 8030 allows. A hash of both, because the push service sees it: with the
    /// ID of the conversation alone it could tell who is in one together.
    /// </summary>
    internal static string TopicOf(Guid userId, Guid conversationId)
    {
        Span<byte> both = stackalloc byte[32];
        userId.TryWriteBytes(both);
        conversationId.TryWriteBytes(both[16..]);
        return System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(both).AsSpan(0, 24));
    }

    private static bool IsWorthAnotherAttempt(PushOutcome outcome) =>
        outcome is PushOutcome.Failed or PushOutcome.RateLimited or PushOutcome.Busy or PushOutcome.Unauthorized;

    /// <summary>As long as the push service asks for, otherwise growing, with jitter (FM-06).</summary>
    private static TimeSpan PauseAfter(PushResult result, int failures)
    {
        if (result.RetryAfter is { } asked && asked > TimeSpan.Zero)
        {
            // Later than that the message is too old anyway.
            return asked < PushRules.Lifetime ? asked : PushRules.Lifetime;
        }

        if (result.Outcome is PushOutcome.Busy)
        {
            return _busyPause * (1 + Random.Shared.NextDouble());
        }

        var pause = _errorPause * Math.Pow(2, Math.Min(failures, 10));
        return (pause < _longestPause ? pause : _longestPause) * (0.5 + (Random.Shared.NextDouble() / 2));
    }

    private async Task RecordAsync(
        IReadOnlyCollection<(SubscribedBrowser Browser, PushResult Result)> results,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var attempts = results.Where(each => each.Result.Outcome is not PushOutcome.Busy).ToArray();
        foreach (var (_, result) in attempts)
        {
            metrics.CountResult(result.Outcome);
        }

        if (attempts.Where(each => each.Result.Outcome is PushOutcome.Gone).Select(each => each.Browser).ToArray()
            is { Length: > 0 } gone)
        {
            await subscriptions.DeleteAsync(gone, cancellationToken);
        }

        // Our key or our list is wrong then, and not the subscription.
        var counted = attempts.Where(each => each.Result.Outcome
            is PushOutcome.Sent or PushOutcome.Failed or PushOutcome.RateLimited or PushOutcome.Rejected).ToArray();
        if (counted.Length > 0)
        {
            await subscriptions.RecordAsync(
                [.. counted.Select(each => new Attempt(
                    each.Browser.Id,
                    each.Result.Outcome is PushOutcome.Sent,
                    each.Result.RetryAfter is { } wait ? now + (wait < _longestRetryAfter ? wait : _longestRetryAfter) : null))],
                now,
                cancellationToken);
        }

        if (Array.Exists(attempts, each => each.Result.Outcome is PushOutcome.Unauthorized))
        {
            LogKeyRefusedOnceAMinute();
        }
    }

    /// <summary>Every push fails then. Once a minute is enough to be seen (RB-09).</summary>
    private void LogKeyRefusedOnceAMinute()
    {
        var last = Interlocked.Read(ref _lastKeyError);
        if ((last == long.MinValue || time.GetElapsedTime(last) > TimeSpan.FromMinutes(1))
            && Interlocked.CompareExchange(ref _lastKeyError, time.GetTimestamp(), last) == last)
        {
            LogKeyRefused(logger);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Sending notifications was interrupted; continuing: {ErrorType}\n{StackTrace}")]
    private static partial void LogInterrupted(ILogger logger, string errorType, string? stackTrace);

    [LoggerMessage(
        LogLevel.Error,
        "A push service refuses the VAPID key (401 or 403). No subscription is deleted for that; see RB-09")]
    private static partial void LogKeyRefused(ILogger logger);
}
