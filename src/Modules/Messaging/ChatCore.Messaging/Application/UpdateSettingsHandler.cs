using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Messaging.Application;

/// <summary>
/// A JSON Merge Patch (RFC 7396) as the client sent it, not validated yet: a field that is left out is Undefined and stays
/// as it is.
/// </summary>
internal sealed record UpdateSettingsCommand(
    Caller Member,
    Guid ConversationId,
    JsonElement MutedUntil,
    JsonElement MutedForSeconds,
    JsonElement Pinned,
    JsonElement Archived);

/// <summary>What somebody sets for themselves in a conversation (FR-028, flow F18). Only their own devices learn of it.</summary>
internal sealed partial class UpdateSettingsHandler(
    IFeatureFlags flags,
    IRateLimiter limiter,
    IConversationSettingsStore settings,
    IInboxStore inbox,
    IUserDirectory directory,
    RealtimeUpdates updates,
    IHostApplicationLifetime lifetime,
    ILogger<UpdateSettingsHandler> logger,
    TimeProvider time)
{
    public const string Flag = "conversations.mute";

    private const string UntilField = "/muted_until";
    private const string ForField = "/muted_for_seconds";
    private const int ShortestSeconds = 60;
    private const int LongestSeconds = 366 * 24 * 60 * 60;
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(5);

    public async Task<Result<ConversationSummaryView>> HandleAsync(
        UpdateSettingsCommand command, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        // They come with STORY-0207. Ignoring them would look like a success.
        if (IsSent(command.Pinned) || IsSent(command.Archived))
        {
            return new Failure(
                FailureKind.RuleViolation, "conversation.setting_not_available", "Pinning and archiving are not available yet.");
        }

        var change = Read(command.MutedUntil, command.MutedForSeconds);
        if (!change.IsSuccess)
        {
            return change.Failure;
        }

        var (member, conversation) = (command.Member, command.ConversationId);
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.ConversationSettingsPerUser, member.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        // From the change on not the token of the request: a client that goes away must not keep it from the other devices
        // (CG-31).
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        ending.CancelAfter(_limit);
        if (change.Value is { IsEmpty: false, Mute: { } mute }
            && !await settings.MuteAsync(member.WorkspaceId, conversation, member.UserId, mute, ending.Token))
        {
            return Failure.NotFound;
        }

        var entries = await inbox.FindAsync(conversation, [member.UserId], ending.Token);
        if (!entries.TryGetValue(member.UserId, out var entry) || entry.LeftAtSeq is not null)
        {
            return Failure.NotFound;
        }

        var people = entry.PeerId is { } peer
            ? await directory.FindAsync(member.WorkspaceId, [peer], ending.Token)
            : null;
        if (!change.Value.IsEmpty)
        {
            await TellDevicesAsync(member, conversation, receivedAt, ending.Token);
        }

        return ReadInboxHandler.ToView(member.UserId, entry, people);
    }

    private async Task TellDevicesAsync(
        Caller member, Guid conversation, DateTimeOffset receivedAt, CancellationToken cancellationToken)
    {
        try
        {
            await updates.ConversationUpdatedAsync(
                member.WorkspaceId, conversation, [member.UserId], receivedAt, cancellationToken);
        }
#pragma warning disable CA1031 // Best effort, like every frame: it is stored, and the next sync brings the same (CG-27).
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogNotTold(logger, conversation, exception);
        }
    }

    [LoggerMessage(LogLevel.Warning, "The devices of a member could not be told about their settings of conversation {ConversationId}")]
    private static partial void LogNotTold(ILogger logger, Guid conversationId, Exception exception);

    private sealed record Change(bool IsEmpty, MuteChange? Mute);

    private static Result<Change> Read(JsonElement until, JsonElement seconds)
    {
        if (IsSent(seconds))
        {
            return IsSent(until)
                ? Failure.Invalid(ForField, "conflict", "Send either muted_until or muted_for_seconds.")
                : seconds.ValueKind is JsonValueKind.Number && seconds.TryGetInt32(out var count)
                    && count is >= ShortestSeconds and <= LongestSeconds
                    ? new Change(IsEmpty: false, new MuteChange(TimeSpan.FromSeconds(count), Until: null))
                    : Failure.Invalid(
                        ForField, "out_of_range", $"The time is between {ShortestSeconds} and {LongestSeconds} seconds.");
        }

        return until.ValueKind switch
        {
            JsonValueKind.Undefined => new Change(IsEmpty: true, Mute: null),
            JsonValueKind.Null => new Change(IsEmpty: false, new MuteChange(For: null, Until: null)),
            JsonValueKind.String when until.ValueEquals("infinity") =>
                new Change(IsEmpty: false, new MuteChange(For: null, DateTimeOffset.MaxValue)),
            // Without the Z it would be read by the time zone of the server. The smallest moment is stored as '-infinity'.
            JsonValueKind.String when until.GetString()!.EndsWith('Z')
                && until.TryGetDateTimeOffset(out var moment) && moment > DateTimeOffset.MinValue =>
                new Change(IsEmpty: false, new MuteChange(For: null, moment)),
            _ => Failure.Invalid(UntilField, "invalid_format", "The value is a moment in UTC with a Z, infinity or null."),
        };
    }

    private static bool IsSent(JsonElement field) => field.ValueKind is not JsonValueKind.Undefined;
}
