namespace ChatCore.Identity.Contracts;

/// <summary>Who hides when they are online (FR-063). For the worker role.</summary>
public interface IHiddenPeople
{
    /// <summary>
    /// Those among <paramref name="userIds"/> whose status nobody may see: they hide it, or there is no such account, or it
    /// is not verified or deleted.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
