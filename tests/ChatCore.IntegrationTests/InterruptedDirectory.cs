using ChatCore.Identity.Contracts;

namespace ChatCore.IntegrationTests;

/// <summary>Lets something happen while a request asks Identity about people.</summary>
internal sealed class InterruptedDirectory(IUserDirectory inner, Func<Task> meanwhile) : IUserDirectory
{
    public async Task<IReadOnlyDictionary<Guid, DirectoryEntry>> FindAsync(
        Guid workspaceId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        await meanwhile().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        return await inner.FindAsync(workspaceId, userIds, cancellationToken);
    }
}
