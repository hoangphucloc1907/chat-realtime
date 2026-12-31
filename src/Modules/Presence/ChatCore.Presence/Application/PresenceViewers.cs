using System.Collections.Concurrent;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Presence.Application;

/// <summary>
/// Tells the clients of this gateway about the people on their screens (message-flows F08). Signals only mark what has to
/// be looked at, and one loop does it in rounds: so an older answer can never overtake a newer one, many signals about the
/// same person cost one look, and a slow Valkey holds up nothing but presence.
/// </summary>
internal sealed partial class PresenceViewers(
    IVisibilityCache cache,
    IEphemeralBus bus,
    PresenceMetrics metrics,
    TimeProvider time,
    ILogger<PresenceViewers> logger) : BackgroundService, IPresenceViewers
{
    private const int BatchSize = 200;

    /// <summary>A client gets an answer to one list in this time, the last one it has sent.</summary>
    private static readonly TimeSpan _pauseBetweenLists = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Assumption: everything is looked at again in this time, because signals may get lost and rights expire in the cache.
    /// </summary>
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan _retry = TimeSpan.FromSeconds(5);

    // Written by the connections and by the bus.
    private readonly ConcurrentDictionary<Guid, Wish> _wishes = new();
    private readonly ConcurrentDictionary<Guid, byte> _changedWishes = new();
    private readonly ConcurrentDictionary<Guid, byte> _changedPeople = new();
    private readonly ConcurrentDictionary<Guid, byte> _changedViewers = new();
    private TaskCompletionSource _signal = NewSignal();

    // Only for the loop.
    private readonly Dictionary<Guid, Viewer> _viewers = [];
    private readonly Dictionary<Guid, HashSet<Viewer>> _viewersByUser = [];
    private readonly Dictionary<Guid, HashSet<Viewer>> _viewersByPerson = [];
    private readonly HashSet<Guid> _unheard = [];
    private bool _hearsRights;
    private bool _hasFailed;

    public void Watch(
        Guid viewerId, Guid connectionId, IReadOnlyCollection<Guid> people, Func<PersonStatus, bool> send)
    {
        _wishes[connectionId] = new Wish(viewerId, [.. people.Distinct().Take(IPresenceViewers.MaxPeople)], send);
        Mark(_changedWishes, connectionId);
    }

    public void Leave(Guid connectionId)
    {
        if (_wishes.TryRemove(connectionId, out _))
        {
            Mark(_changedWishes, connectionId);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var nextLook = time.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested)
        {
            var isLook = time.GetUtcNow() >= nextLook;
            _hasFailed = false;
            await RunRoundAsync(isLook);
            var now = time.GetUtcNow();
            if (isLook)
            {
                nextLook = now + _interval;
            }

            if (_hasFailed && nextLook > now + _retry)
            {
                nextLook = now + _retry; // What this round could not read must not wait.
            }

            var wait = _changedWishes.IsEmpty ? nextLook - now : _pauseBetweenLists / 5;
            await Volatile.Read(ref _signal).Task.WaitAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, time, stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            // Before the marks are taken, so that one that comes meanwhile leads to another round.
            Volatile.Write(ref _signal, NewSignal());
        }
    }

    private async Task RunRoundAsync(bool isLook)
    {
        var looks = new Dictionary<Viewer, HashSet<Guid>>();
        if (isLook)
        {
            await HearAgainAsync();
        }

        await ApplyWishesAsync(looks);
        foreach (var person in Take(_changedPeople))
        {
            foreach (var viewer in _viewersByPerson.GetValueOrDefault(person) ?? [])
            {
                LookAt(viewer, [person]);
            }
        }

        foreach (var viewer in isLook
            ? _viewers.Values
            : Take(_changedViewers).SelectMany(user => _viewersByUser.GetValueOrDefault(user) ?? []))
        {
            LookAt(viewer, viewer.People);
        }

        var questions = new ConcurrentDictionary<Question, byte>();
        foreach (var batch in looks.Chunk(BatchSize))
        {
            await Task.WhenAll(batch.Select(look => LookAsync(look.Key, [.. look.Value], isLook, questions)));
        }

        if (!questions.IsEmpty)
        {
            await TryAsync(() => cache.AskAsync([.. questions.Keys]));
        }

        void LookAt(Viewer viewer, IEnumerable<Guid> people)
        {
            if (!looks.TryGetValue(viewer, out var known))
            {
                looks.Add(viewer, known = []);
            }

            known.UnionWith(people);
        }
    }

    private async Task LookAsync(
        Viewer viewer, IReadOnlyList<Guid> people, bool isLook, ConcurrentDictionary<Question, byte> questions)
    {
        if (people.Count == 0)
        {
            return;
        }

        View? view = null;
        await TryAsync(async () => view = await cache.ReadAsync(viewer.UserId, people));
        if (view is { IsViewerKnown: false })
        {
            questions.TryAdd(new Question(viewer.UserId, IsViewer: true), 0);
        }

        for (var index = 0; index < people.Count; index++)
        {
            var (person, status) = (people[index], view?.People[index]);
            if (status is not null)
            {
                viewer.Unknown.Remove(person);
            }
            else
            {
                if (view is { IsViewerKnown: true })
                {
                    questions.TryAdd(new Question(person, IsViewer: false), 0);
                }

                // The answer normally comes at once. Without one, what was told before does not stay for ever,
                // also if it was for an earlier list.
                if (!isLook || viewer.Unknown.Add(person))
                {
                    continue;
                }

                status = PresenceStatuses.Hidden(person);
            }

            if (viewer.Told.GetValueOrDefault(person) != status && viewer.Send(status))
            {
                viewer.Told[person] = status;
                metrics.CountFrame();
            }
        }
    }

    private async Task ApplyWishesAsync(Dictionary<Viewer, HashSet<Guid>> looks)
    {
        var now = time.GetTimestamp();
        var (added, removed) = (new HashSet<Guid>(), new HashSet<Guid>());
        foreach (var connection in Take(_changedWishes))
        {
            var viewer = _viewers.GetValueOrDefault(connection);
            if (!_wishes.TryGetValue(connection, out var wish))
            {
                if (viewer is not null)
                {
                    _viewers.Remove(connection);
                    Remove(_viewersByUser, viewer.UserId, viewer);
                    Replace(viewer, []);
                }

                continue;
            }

            if (viewer is null)
            {
                _viewers.Add(connection, viewer = new Viewer(wish.UserId));
                Add(_viewersByUser, viewer.UserId, viewer);
            }
            else if (time.GetElapsedTime(viewer.ListedAt, now) < _pauseBetweenLists)
            {
                _changedWishes.TryAdd(connection, 0); // Later, and then whatever is the last list.
                continue;
            }

            viewer.ListedAt = now;
            viewer.Send = wish.Send;
            Replace(viewer, wish.People);
            viewer.Told.Clear(); // The client may have forgotten what it was told before.
            looks[viewer] = [.. wish.People];
        }

        // Listening before looking: a change in between is seen by one of the two.
        await Task.WhenAll(added.Where(_viewersByPerson.ContainsKey).Select(HearAsync));
        await Task.WhenAll(removed.Where(person => !_viewersByPerson.ContainsKey(person)).Select(person =>
        {
            _unheard.Remove(person);
            return TryAsync(() => bus.UnsubscribeAsync(PresenceChannels.Of(person)));
        }));
        metrics.SetSubscriptions(_viewersByPerson.Count);

        void Replace(Viewer viewer, IReadOnlyCollection<Guid> people)
        {
            foreach (var person in viewer.People.Except(people))
            {
                viewer.Unknown.Remove(person);
                if (Remove(_viewersByPerson, person, viewer) && !added.Remove(person))
                {
                    removed.Add(person);
                }
            }

            foreach (var person in people.Except(viewer.People))
            {
                if (Add(_viewersByPerson, person, viewer) && !removed.Remove(person))
                {
                    added.Add(person);
                }
            }

            viewer.People = people;
        }
    }

    private async Task HearAsync(Guid person)
    {
        if (!await TryAsync(() => bus.SubscribeAsync(PresenceChannels.Of(person), _ => Mark(_changedPeople, person))))
        {
            lock (_unheard)
            {
                _unheard.Add(person);
            }
        }
    }

    private async Task HearAgainAsync()
    {
        _hearsRights = _hearsRights || await TryAsync(() => bus.SubscribeAsync(PresenceChannels.Rights, users =>
        {
            foreach (var user in users.Split(','))
            {
                if (Guid.TryParse(user, out var id))
                {
                    _changedViewers.TryAdd(id, 0);
                }
            }

            Volatile.Read(ref _signal).TrySetResult();
        }));

        var people = _unheard.ToArray();
        _unheard.Clear();
        await Task.WhenAll(people.Select(HearAsync));
    }

    private async Task<bool> TryAsync(Func<Task> operation)
    {
        try
        {
            await operation();
            return true;
        }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). Valkey is away, and messages go on without it.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (!_hasFailed)
            {
                _hasFailed = true;
                LogFailed(logger, exception);
            }

            return false;
        }
    }

    private void Mark(ConcurrentDictionary<Guid, byte> marks, Guid id)
    {
        marks.TryAdd(id, 0);
        Volatile.Read(ref _signal).TrySetResult();
    }

    /// <summary>One that is marked again meanwhile is taken in the next round, too.</summary>
    private static List<Guid> Take(ConcurrentDictionary<Guid, byte> marks) =>
        [.. marks.Keys.Where(id => marks.TryRemove(id, out _))];

    /// <summary>True for the first viewer.</summary>
    private static bool Add(Dictionary<Guid, HashSet<Viewer>> index, Guid key, Viewer viewer)
    {
        if (index.TryGetValue(key, out var viewers))
        {
            viewers.Add(viewer);
            return false;
        }

        index.Add(key, [viewer]);
        return true;
    }

    /// <summary>True for the last viewer.</summary>
    private static bool Remove(Dictionary<Guid, HashSet<Viewer>> index, Guid key, Viewer viewer)
    {
        var viewers = index[key];
        viewers.Remove(viewer);
        return viewers.Count == 0 && index.Remove(key);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed record Wish(Guid UserId, IReadOnlyCollection<Guid> People, Func<PersonStatus, bool> Send);

    private sealed class Viewer(Guid userId)
    {
        public Guid UserId => userId;

        public IReadOnlyCollection<Guid> People { get; set; } = [];

        public Func<PersonStatus, bool> Send { get; set; } = _ => false;

        public long ListedAt { get; set; }

        /// <summary>What the client has got last.</summary>
        public Dictionary<Guid, PersonStatus> Told { get; } = [];

        /// <summary>Not known at the last look.</summary>
        public HashSet<Guid> Unknown { get; } = [];
    }

    [LoggerMessage(LogLevel.Warning, "Changes of presence cannot be read; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
