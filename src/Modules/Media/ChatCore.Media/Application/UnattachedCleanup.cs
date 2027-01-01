using ChatCore.Identity.Contracts;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Domain;
using ChatCore.Messaging.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Media.Application;

/// <summary>
/// Deletes files that belong to nothing 24 hours after they were asked for (ADR-0012 §7), also uploads that were never
/// reported. An event that is late must not cost anybody their file: so before that it asks the messages and the people
/// themselves, and attaches what they name.
/// </summary>
internal sealed partial class UnattachedCleanup(
    IBindingStore store,
    IAttachmentReferences references,
    IUserDirectory directory,
    MediaMetrics metrics,
    TimeProvider time,
    ILogger<UnattachedCleanup> logger) : BackgroundService
{
    private const int BatchSize = 200;
    private const int MaxBatches = 100;
    private static readonly TimeSpan _interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan _pauseAfterFailure = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = _interval;
            try
            {
                // Not for ever, whatever is found.
                for (var batches = 0; batches < MaxBatches && await RunAsync(stoppingToken) == BatchSize; batches++)
                {
                }
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). What is left comes again.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(logger, exception);
                }

                wait = _pauseAfterFailure;
            }

            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Returns how many files it has looked at.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var files = await store.FindUnattachedAsync(
            time.GetUtcNow() - UnattachedFiles.Lifetime, BatchSize, cancellationToken);
        var named = await references.FindAsync(
            [.. files.Where(file => file.Purpose == AttachmentPurpose.Message).Select(file => file.Id)], cancellationToken);
        var owners = new Dictionary<Guid, DirectoryEntry>();
        foreach (var workspace in files.Where(file => file.Purpose == AttachmentPurpose.Avatar).GroupBy(file => file.WorkspaceId))
        {
            foreach (var (id, entry) in await directory.FindAsync(
                workspace.Key, [.. workspace.Select(file => file.UploaderId).Distinct()], cancellationToken))
            {
                owners[id] = entry;
            }
        }

        var unused = new List<Guid>();
        foreach (var file in files)
        {
            if (named.TryGetValue(file.Id, out var place))
            {
                await store.BindAsync(
                    file.Id, file.WorkspaceId, file.UploaderId, (place.ConversationId, place.Seq), null, cancellationToken);
            }
            else if (file.Purpose == AttachmentPurpose.Avatar
                && owners.TryGetValue(file.UploaderId, out var owner) && owner.User.AvatarAttachmentId == file.Id)
            {
                await store.BindAvatarAsync(file.UploaderId, file.Id, cancellationToken);
            }
            else
            {
                unused.Add(file.Id);
            }
        }

        metrics.CountDeleted(await store.DeleteAsync(unused, cancellationToken));
        return files.Count;
    }

    [LoggerMessage(LogLevel.Warning, "Files that belong to nothing could not be deleted; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
