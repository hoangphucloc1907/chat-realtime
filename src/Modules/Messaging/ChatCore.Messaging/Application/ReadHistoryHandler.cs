using System.Text.Json.Serialization;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

internal sealed record ReadHistoryQuery(
    Caller Reader, Guid ConversationId, long? AfterSeq, long? BeforeSeq, long? AroundSeq, int? Limit);

/// <summary>The position of a conversation that clients compare when they sync (ADR-0009).</summary>
internal sealed record HeadView(long LastSeq, long LastModSeq, long MembershipVersion);

/// <summary>Messages in ascending order of seq.</summary>
internal sealed record HistoryPage(
    IReadOnlyList<MessageView> Items,
    bool HasMoreBefore,
    bool HasMoreAfter,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeadView? Head);

/// <summary>One page of the messages a member may read (FR-042, FR-072).</summary>
internal sealed class ReadHistoryHandler(IMessageStore store)
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 100;
    private const long MaxSeq = 9_007_199_254_740_991; // The largest integer of JavaScript.

    public async Task<Result<HistoryPage>> HandleAsync(ReadHistoryQuery query, CancellationToken cancellationToken)
    {
        if (Validate(query) is { } invalid)
        {
            return invalid;
        }

        var membership = await store.FindMembershipAsync(
            query.ConversationId, query.Reader.WorkspaceId, query.Reader.UserId, cancellationToken);
        if (membership is null)
        {
            return Failure.NotFound;
        }

        var limit = query.Limit ?? DefaultLimit;
        var window = membership.Window;
        var range = query switch
        {
            { AfterSeq: { } seq } => HistoryRange.After(window, seq, limit),
            { BeforeSeq: { } seq } => HistoryRange.Before(window, seq, limit),
            _ => HistoryRange.Around(window, query.AroundSeq!.Value, limit),
        };

        // A second statement, but no gap between the two: every message up to last_seq was committed together with it.
        var messages = range.IsEmpty
            ? []
            : await store.ReadAsync(query.ConversationId, range.First, range.Last, cancellationToken);
        return new HistoryPage(
            [.. messages.Select(message => MessageView.For(query.Reader.UserId, message))],
            range.HasMoreBefore,
            range.HasMoreAfter,
            // A former member does not learn how the conversation goes on (BR-008).
            membership.LeftAtSeq is null
                ? new HeadView(membership.LastSeq, membership.LastModSeq, membership.MembershipVersion)
                : null);
    }

    private static Failure? Validate(ReadHistoryQuery query)
    {
        if (new[] { query.AfterSeq, query.BeforeSeq, query.AroundSeq }.Count(seq => seq is not null) != 1)
        {
            return new Failure(
                FailureKind.Invalid, "validation_error", "Exactly one of after_seq, before_seq and around_seq is required.");
        }

        return CheckSeq("/after_seq", query.AfterSeq)
            ?? CheckSeq("/before_seq", query.BeforeSeq)
            ?? CheckSeq("/around_seq", query.AroundSeq)
            ?? (query.Limit is < 1 or > MaxLimit
                ? Failure.Invalid("/limit", "out_of_range", $"The limit is between 1 and {MaxLimit}.")
                : null);
    }

    private static Failure? CheckSeq(string field, long? seq) => seq is < 0 or > MaxSeq
        ? Failure.Invalid(field, "out_of_range", "The seq is out of range.")
        : null;
}
