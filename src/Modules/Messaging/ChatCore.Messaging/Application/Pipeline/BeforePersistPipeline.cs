using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Results;
using Microsoft.Extensions.Logging;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>Runs the before_persist hooks, one after the other and each with a time limit (extensibility §2.2).</summary>
internal sealed partial class BeforePersistPipeline(
    IEnumerable<IBeforePersistHook> hooks,
    MessagingOptions options,
    TimeProvider time,
    ILogger<BeforePersistPipeline> logger)
{
    private readonly IBeforePersistHook[] _hooks = [.. hooks.OrderBy(hook => hook.Order)];
    private readonly TimeSpan _timeout = TimeSpan.FromMilliseconds(options.HookTimeoutMilliseconds);

    public async Task<Result<MessageDraft>> RunAsync(
        MessageDraft draft, SendContext context, CancellationToken cancellationToken)
    {
        foreach (var hook in _hooks)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_timeout);
            Result<MessageDraft> result;
            try
            {
                // WaitAsync as well, for a hook that does not observe the token.
                result = await hook.OnBeforePersistAsync(draft, context, deadline.Token).AsTask()
                    .WaitAsync(_timeout, time, cancellationToken);
            }
            catch (Exception exception) when (
                exception is TimeoutException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // The hook may be a security check, so the message is not stored without its answer (CG-07).
                LogTimeout(logger, hook.GetType().Name);
                return new Failure(FailureKind.Unavailable, "hook_timeout", "A check took too long. Try again.");
            }

            if (!result.IsSuccess)
            {
                return result;
            }

            draft = result.Value;
        }

        // Last, and not a hook: a hook may have changed any part of the draft.
        return DraftLimits.Apply(draft);
    }

    [LoggerMessage(LogLevel.Warning, "The before_persist hook {Hook} timed out; the message was refused")]
    private static partial void LogTimeout(ILogger logger, string hook);
}
