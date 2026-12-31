using System.Collections.Concurrent;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Presence.Application;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatCore.IntegrationTests;

/// <summary>The cache of the gateways in the hands of a test.</summary>
internal sealed class FakeVisibilityCache : IVisibilityCache
{
    public ConcurrentQueue<Question> Asked { get; } = new();

    public ConcurrentDictionary<Guid, bool> Stored { get; } = new();

    /// <summary>What a viewer is told; null while it is not known.</summary>
    public Func<Guid, PersonStatus?> Answer { get; set; } = _ => null;

    public Task<View> ReadAsync(Guid viewerId, IReadOnlyList<Guid> people) =>
        Task.FromResult(new View(true, [.. people.Select(Answer)]));

    public Task AskAsync(IReadOnlyCollection<Question> questions)
    {
        foreach (var question in questions)
        {
            Asked.Enqueue(question);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<Question>> TakeQuestionsAsync()
    {
        var taken = new List<Question>();
        while (taken.Count < 100 && Asked.TryDequeue(out var question))
        {
            taken.Add(question);
        }

        return Task.FromResult<IReadOnlyCollection<Question>>(taken);
    }

    public Task ForgetAsync(IReadOnlyCollection<Guid> userIds, bool withHiding) => Task.CompletedTask;

    public Task<string?> ReadVersionAsync(Guid userId) => Task.FromResult<string?>(null);

    public Task<bool> TryStoreAsync(Guid userId, string? version, bool isHiding, IReadOnlyCollection<Guid>? visible)
    {
        Stored[userId] = isHiding;
        return Task.FromResult(true);
    }

    public Task StoreLastSeenAsync(Guid userId, DateTimeOffset? at, bool isUnsaved) => Task.CompletedTask;
}

public sealed class PresenceAnswersTests
{
    [Fact]
    public async Task Somebody_who_cannot_be_looked_up_does_not_hold_up_the_others_and_is_tried_again()
    {
        var people = Enumerable.Range(0, 100).Select(_ => Cluster.NewId()).ToArray();
        var cache = new FakeVisibilityCache();
        await cache.AskAsync([.. people.Select(person => new Question(person, IsViewer: false))]);
        var sources = new Sources { Broken = people[0] };
        using var answers = new PresenceAnswers(
            cache,
            new Visibility(cache, sources, sources, sources),
            new FastClock(),
            NullLogger<PresenceAnswers>.Instance);
        await answers.StartAsync(TestContext.Current.CancellationToken);

        await WaitAsync(() => cache.Stored.Count == 99);
        sources.Broken = null;
        await WaitAsync(() => cache.Stored.ContainsKey(people[0]));
        await answers.StopAsync(TestContext.Current.CancellationToken);
    }

    private static async Task WaitAsync(Func<bool> isTrue)
    {
        for (var attempt = 0; attempt < 200 && !isTrue(); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(isTrue());
    }

    private sealed class Sources : IHiddenPeople, IMembershipQuery, ILastSeenStore
    {
        public Guid? Broken { get; set; }

        public async Task<IReadOnlySet<Guid>> FindAsync(
            IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return Broken is { } broken && userIds.Contains(broken)
                ? throw new TimeoutException("The database is slow")
                : new HashSet<Guid>();
        }

        public Task<IReadOnlyCollection<Guid>> FindPeopleSharingAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>([]);

        public Task<IReadOnlyCollection<Guid>> FindMembersAsync(Guid conversationId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>([]);

        public Task SaveAsync(IReadOnlyDictionary<Guid, DateTimeOffset> seen, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<DateTimeOffset?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<DateTimeOffset?>(null);
    }
}
