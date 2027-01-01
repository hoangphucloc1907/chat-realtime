using ChatCore.Notification.Application.Ports;
using ChatCore.Notification.Domain;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Notification.Infrastructure;

/// <summary>All times come from the worker: with two clocks a row could be due and not yet allowed, again and again.</summary>
internal sealed class PostgreSqlPendingPushes(NpgsqlDataSource database, PushRules rules) : IPendingPushes
{
    // Rows that wait anyway are left out before the insert, which would lock each of them for every message of a busy group.
    // A claim that comes in between has committed before its worker reads the messages, so it sees the one of this event.
    private const string Note = """
        INSERT INTO notification.pending_pushes AS waiting (user_id, conversation_id, due_at, looked_at)
        SELECT DISTINCT user_id, @conversation, @now, @now
          FROM notification.push_subscriptions s
         WHERE user_id = ANY(@people)
           AND NOT EXISTS (
             SELECT FROM notification.pending_pushes w
              WHERE w.user_id = s.user_id AND w.conversation_id = @conversation AND w.due_at IS NOT NULL
                AND (w.missing_on = '{}' OR w.due_at <= greatest(@now, w.looked_at + @pause)))
         ORDER BY user_id
        ON CONFLICT (user_id, conversation_id) DO UPDATE SET due_at = CASE
             WHEN waiting.due_at IS NULL
               THEN greatest(@now, waiting.last_push_at + @pause, waiting.looked_at + @rest)
             ELSE least(waiting.due_at, greatest(@now, waiting.looked_at + @pause)) END
         WHERE waiting.due_at IS NULL OR waiting.missing_on <> '{}'
        """;

    private const string Claim = """
        WITH due AS (
          SELECT user_id, conversation_id, coalesce(due_at, leased_until) AS since
            FROM notification.pending_pushes
           WHERE (due_at <= @now OR leased_until <= @now) AND (leased_until IS NULL OR leased_until <= @now)
           ORDER BY since
           LIMIT @limit
             FOR UPDATE SKIP LOCKED
        )
        UPDATE notification.pending_pushes p
           SET due_at = NULL, leased_until = @until, looked_at = @now
          FROM due
         WHERE p.user_id = due.user_id AND p.conversation_id = due.conversation_id
        RETURNING p.user_id, p.conversation_id, due.since, p.leased_until, p.done_seq, p.last_push_at, p.sent_seq,
                  p.missing_on, p.failures
        """;

    // due_at is not null here when something has arrived since the claim.
    private const string Finish = """
        UPDATE notification.pending_pushes
           SET leased_until = NULL, done_seq = @done, last_push_at = @last, sent_seq = @sent, missing_on = @missing,
               failures = @failures,
               due_at = CASE
                 WHEN @again IS NOT NULL AND (due_at IS NULL OR @missing = '{}') THEN @again
                 WHEN @again IS NOT NULL THEN least(@again, @now + @pause)
                 WHEN due_at IS NOT NULL THEN greatest(due_at, @last + @pause) END
         WHERE user_id = @user AND conversation_id = @conversation AND leased_until = @lease
        """;

    private const string Clear = """
        DELETE FROM notification.pending_pushes WHERE due_at IS NULL AND leased_until IS NULL AND looked_at < @before
        """;

    /// <summary>Between two looks that led to nothing, for somebody who has muted a very busy group.</summary>
    private static readonly TimeSpan _rest = TimeSpan.FromSeconds(1);

    public async Task NoteAsync(
        Guid conversationId, IReadOnlyCollection<Guid> people, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (people.Count == 0)
        {
            return;
        }

        await using var command = database.CreateCommand(Note);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("people", people.ToArray());
        command.Parameters.AddWithValue("now", now.UtcDateTime);
        command.Parameters.AddWithValue("pause", rules.Pause);
        command.Parameters.AddWithValue("rest", _rest);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PendingPush>> ClaimAsync(
        int limit, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(Claim);
        command.Parameters.AddWithValue("now", now.UtcDateTime);
        command.Parameters.AddWithValue("until", (now + lease).UtcDateTime);
        command.Parameters.AddWithValue("limit", limit);
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        var claimed = new List<PendingPush>();
        while (await row.ReadAsync(cancellationToken))
        {
            claimed.Add(ToPush(row));
        }

        return claimed;
    }

    private static PendingPush ToPush(NpgsqlDataReader row) => new(
        row.GetGuid(0),
        row.GetGuid(1),
        new DateTimeOffset(row.GetDateTime(2)),
        new DateTimeOffset(row.GetDateTime(3)),
        row.GetInt64(4),
        row.IsDBNull(5) ? null : new DateTimeOffset(row.GetDateTime(5)),
        row.GetInt64(6),
        row.GetFieldValue<Guid[]>(7),
        row.GetInt32(8));

    public async Task FinishAsync(
        PendingPush push, DateTimeOffset? lookAgainAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(Finish);
        command.Parameters.AddWithValue("user", push.UserId);
        command.Parameters.AddWithValue("conversation", push.ConversationId);
        command.Parameters.AddWithValue("lease", push.Lease.UtcDateTime);
        command.Parameters.AddWithValue("done", push.DoneSeq);
        command.Parameters.AddWithValue(
            "last", NpgsqlDbType.TimestampTz, (object?)push.LastPushAt?.UtcDateTime ?? DBNull.Value);
        command.Parameters.AddWithValue("sent", push.SentSeq);
        command.Parameters.AddWithValue("missing", push.MissingOn.ToArray());
        command.Parameters.AddWithValue("failures", push.Failures);
        command.Parameters.AddWithValue(
            "again", NpgsqlDbType.TimestampTz, (object?)lookAgainAt?.UtcDateTime ?? DBNull.Value);
        command.Parameters.AddWithValue("now", now.UtcDateTime);
        command.Parameters.AddWithValue("pause", rules.Pause);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task ClearAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(Clear);
        command.Parameters.AddWithValue("before", before.UtcDateTime);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
