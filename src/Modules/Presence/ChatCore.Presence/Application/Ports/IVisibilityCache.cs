using ChatCore.Presence.Contracts;

namespace ChatCore.Presence.Application.Ports;

/// <summary>What a gateway may tell a viewer. A status is null, and the viewer unknown, when the cache cannot say it.</summary>
internal sealed record View(bool IsViewerKnown, IReadOnlyList<PersonStatus?> People);

/// <summary>Somebody about whom the cache has to be filled.</summary>
/// <param name="UserId">The person.</param>
/// <param name="IsViewer">Whether it is also needed whom they may see.</param>
internal readonly record struct Question(Guid UserId, bool IsViewer);

/// <summary>
/// Who may see whom, in Valkey: written by the worker from the other modules, read by the gateways, which do not access
/// PostgreSQL. What is missing is neither a yes nor a no: the gateway asks, and the worker fills it.
/// </summary>
internal interface IVisibilityCache
{
    /// <summary>
    /// The state of each person as this viewer may see it, all of one moment. The only place where a gateway learns a
    /// status, so there is no way around the rights.
    /// </summary>
    Task<View> ReadAsync(Guid viewerId, IReadOnlyList<Guid> people);

    Task AskAsync(IReadOnlyCollection<Question> questions);

    /// <summary>Takes some of the questions; a question that gets lost afterwards is asked again.</summary>
    Task<IReadOnlyCollection<Question>> TakeQuestionsAsync();

    /// <summary>
    /// Forgets whom these people may see, and with <paramref name="withHiding"/> whether they hide, and tells the gateways.
    /// An answer that was looked up before this is not stored any more.
    /// </summary>
    Task ForgetAsync(IReadOnlyCollection<Guid> userIds, bool withHiding);

    /// <summary>To be read before looking up an answer.</summary>
    Task<string?> ReadVersionAsync(Guid userId);

    /// <summary>False, without a change, when something was forgotten since the version was read.</summary>
    /// <param name="userId">The person.</param>
    /// <param name="version">From <see cref="ReadVersionAsync"/>.</param>
    /// <param name="isHiding">Whether nobody may see them, nor they anybody.</param>
    /// <param name="visible">Whom they may see; null when nobody has asked.</param>
    Task<bool> TryStoreAsync(Guid userId, string? version, bool isHiding, IReadOnlyCollection<Guid>? visible);

    /// <summary>
    /// When somebody was last seen, unless a later time is known. Null: nothing is known, but the question is answered.
    /// With <paramref name="isUnsaved"/> it is a new sign of life, which PostgreSQL does not have yet.
    /// </summary>
    Task StoreLastSeenAsync(Guid userId, DateTimeOffset? at, bool isUnsaved);
}
