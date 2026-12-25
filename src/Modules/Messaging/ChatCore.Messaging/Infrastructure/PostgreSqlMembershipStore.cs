using System.Data;
using System.Data.Common;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Events;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Outbox;
using ChatCore.Platform.Results;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlMembershipStore(
    NpgsqlDataSource dataSource,
    IIdempotencyKeys idempotency,
    IOutboxWriter outbox,
    IAuditLog audit,
    MessageStoreMetrics metrics,
    TimeProvider time) : IMembershipStore
{
    private static readonly EventType _memberAdded = EventType.Parse(MemberAddedV1.EventType);
    private static readonly EventType _memberRemoved = EventType.Parse(MemberRemovedV1.EventType);
    private static readonly EventType _roleChanged = EventType.Parse(MemberRoleChangedV1.EventType);
    private static readonly EventType _conversationUpdated = EventType.Parse(ConversationUpdatedV1.EventType);

    // One statement, so the right to read and the members are from the same moment. No row: no access; a row without a
    // member: nobody is left after the cursor.
    private const string List = """
        SELECT page.user_id, page.member_type, page.role, page.joined_at
          FROM messaging.conversations c
          JOIN messaging.conversation_members reader
            ON reader.conversation_id = c.id AND reader.user_id = @reader AND reader.left_at_seq IS NULL
          LEFT JOIN LATERAL (
            SELECT * FROM messaging.conversation_members m
             WHERE m.conversation_id = c.id AND m.left_at_seq IS NULL AND (@after IS NULL OR m.user_id > @after)
             ORDER BY m.user_id
             LIMIT @limit) page ON true
         WHERE c.id = @conversation AND c.workspace_id = @workspace AND c.status = 'active'
         ORDER BY page.user_id
        """;

    private const string ReadConversation = """
        SELECT kind, member_count FROM messaging.conversations
         WHERE id = @conversation AND workspace_id = @workspace AND status = 'active'
        """;

    // The lock that sending a message takes as well, until the end of the transaction.
    private const string LockConversation = $"""
        {ReadConversation}
           FOR NO KEY UPDATE
        """;

    private const string ReadPeople = """
        SELECT user_id, role, left_at_seq IS NULL FROM messaging.conversation_members
         WHERE conversation_id = @conversation AND user_id = ANY(@people)
        """;

    // The same allocation as for a message that is sent (ADR-0007): seq has no gaps, because a rollback gives it back.
    // Without members a group is archived (BR-007), and whoever waits for the lock does not find it any more.
    private const string AllocateSeq = """
        UPDATE messaging.conversations
           SET last_seq = last_seq + 1, membership_version = membership_version + 1,
               member_count = member_count + @difference, last_activity_at = now(), updated_at = now(),
               status = CASE WHEN member_count + @difference = 0 THEN 'archived' ELSE status END
         WHERE id = @conversation
        RETURNING last_seq, membership_version, status = 'archived'
        """;

    // The system message is the first one they can read. For somebody who comes back, the new window replaces the old one
    // (BR-008), and rights have to be given again; muted, pinned and archived are their own settings and stay.
    private const string OpenWindows = """
        INSERT INTO messaging.conversation_members AS m
          (conversation_id, user_id, workspace_id, joined_at_seq, last_delivered_seq, last_read_seq)
        SELECT @conversation, person, @workspace, @seq - 1, @seq - 1, @seq - 1 FROM unnest(@people) AS person
        ON CONFLICT (conversation_id, user_id) DO UPDATE
           SET role = 'member', joined_at_seq = excluded.joined_at_seq, joined_at = now(),
               left_at_seq = NULL, left_at = NULL, left_title = NULL, left_avatar_attachment_id = NULL,
               last_delivered_seq = GREATEST(m.last_delivered_seq, excluded.last_delivered_seq),
               last_read_seq = GREATEST(m.last_read_seq, excluded.last_read_seq)
         WHERE m.left_at_seq IS NOT NULL
        """;

    // The system message is the last one they can read, and the name and picture stay as they are now (BR-008). The row of
    // the conversation is locked, so nobody is changing them at the same moment.
    private const string CloseWindow = """
        UPDATE messaging.conversation_members m
           SET left_at_seq = @seq, left_at = now(), left_title = c.title, left_avatar_attachment_id = c.avatar_attachment_id
          FROM messaging.conversations c
         WHERE c.id = @conversation AND m.conversation_id = c.id AND m.user_id = @person AND m.left_at_seq IS NULL
        """;

    // One statement for both people of a transfer.
    private const string ChangeRoles = """
        UPDATE messaging.conversation_members
           SET role = CASE WHEN user_id = @person THEN @role ELSE @other_role END
         WHERE conversation_id = @conversation AND user_id = ANY(@people) AND left_at_seq IS NULL
        """;

    private const string ReadMember = """
        SELECT user_id, member_type, role, joined_at FROM messaging.conversation_members
         WHERE conversation_id = @conversation AND user_id = @person
        """;

    // Like the sender of any other message (BR-013).
    private const string MarkReadByActor = """
        UPDATE messaging.conversation_members
           SET last_read_seq = @seq, last_delivered_seq = GREATEST(last_delivered_seq, @seq)
         WHERE conversation_id = @conversation AND user_id = @actor
        """;

    public async Task<IReadOnlyList<Member>?> ListAsync(
        Guid conversationId,
        Guid workspaceId,
        Guid readerId,
        Guid? after,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(List);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("reader", readerId);
        command.Parameters.AddWithValue("after", NpgsqlDbType.Uuid, (object?)after ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", limit);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        List<Member>? members = null;
        while (await rows.ReadAsync(cancellationToken))
        {
            members ??= [];
            if (!await rows.IsDBNullAsync(0, cancellationToken))
            {
                members.Add(ToMember(rows));
            }
        }

        return members;
    }

    public async Task<Roster?> ReadAsync(
        Guid conversationId, Guid workspaceId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        // One snapshot for both statements: a refusal is not checked again, so it must be about a state that existed.
        await using var transaction = await connection.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        return await ReadRosterAsync(
            connection, ReadConversation, conversationId, workspaceId, userIds, cancellationToken);
    }

    public async Task<Result<AdditionOutcome>> AddAsync(
        MembershipChange change,
        Addition plan,
        IdempotentRequest? request,
        StoredResponse response,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (request is not null)
        {
            var earlier = await idempotency.BeginAsync(request, transaction, cancellationToken);
            if (!earlier.IsSuccess)
            {
                return earlier.Failure;
            }

            if (earlier.Value is { } first)
            {
                return new AdditionOutcome(IsOutdated: false, first, Message: null);
            }
        }

        Guid[] requested = [.. plan.Added, .. plan.AlreadyMembers];
        var roster = await LockAsync(connection, change, requested, cancellationToken);
        if (roster is null)
        {
            return Failure.NotFound;
        }

        var current = roster.PlanAddition(change.ActorId, requested);
        if (!current.IsSuccess)
        {
            return current.Failure;
        }

        if (!current.Value.IsSameAs(plan))
        {
            // The message names other people than those who would be added now.
            return new AdditionOutcome(IsOutdated: true, Response: null, Message: null);
        }

        var message = change.Message is null
            ? null
            : await AddAsync(connection, transaction, change, plan.Added, cancellationToken);
        if (request is not null)
        {
            await idempotency.CompleteAsync(request, response, transaction, cancellationToken);
        }

        // Not the token of the request, as for every message (CG-31).
        await transaction.CommitAsync(CancellationToken.None);
        return new AdditionOutcome(IsOutdated: false, response, message);
    }

    public async Task<Result<Message?>> RemoveAsync(
        MembershipChange change, Guid personId, AuditEntry? auditEntry, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var roster = await LockAsync(connection, change, [personId], cancellationToken);
        if (roster is null)
        {
            return Failure.NotFound;
        }

        var plan = roster.PlanRemoval(change.ActorId, personId);
        if (!plan.IsSuccess)
        {
            return plan.Failure;
        }

        if (plan.Value is Removal.AlreadyGone)
        {
            return (Message?)null;
        }

        var (seq, version, isArchived) = await AllocateSeqAsync(
            connection, change.ConversationId, -1, cancellationToken);
        var message = await InsertMessageAsync(connection, change, seq, cancellationToken);
        await using (var close = CreateCommand(connection, CloseWindow, change.ConversationId))
        {
            close.Parameters.AddWithValue("seq", seq);
            close.Parameters.AddWithValue("person", personId);
            EnsureChanged(1, await close.ExecuteNonQueryAsync(cancellationToken));
        }

        await MarkReadAsync(connection, change, seq, cancellationToken);
        var hasLeft = change.ActorId == personId;
        await outbox.AddAsync(
            new OutboxEvent(_memberRemoved, change.ConversationId, change.WorkspaceId, new MemberRemovedV1(
                change.ConversationId,
                personId,
                hasLeft ? null : change.ActorId,
                hasLeft ? "left" : "removed",
                seq,
                version)),
            transaction,
            cancellationToken);
        await outbox.AddAsync(
            SystemMessageRows.ToEvent(message, change.WorkspaceId, version), transaction, cancellationToken);
        if (isArchived)
        {
            await outbox.AddAsync(
                new OutboxEvent(_conversationUpdated, change.ConversationId, change.WorkspaceId, new ConversationUpdatedV1(
                    change.ConversationId, ["status"], seq)),
                transaction,
                cancellationToken);
        }

        if (auditEntry is not null)
        {
            await audit.WriteAsync(auditEntry, transaction, cancellationToken);
        }

        await transaction.CommitAsync(CancellationToken.None);
        return message;
    }

    public async Task<Result<RoleOutcome>> ChangeRoleAsync(
        MembershipChange change, Guid personId, string role, AuditEntry auditEntry, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var roster = await LockAsync(connection, change, [personId], cancellationToken);
        if (roster is null)
        {
            return Failure.NotFound;
        }

        var plan = roster.PlanRoleChange(change.ActorId, personId, role);
        if (!plan.IsSuccess)
        {
            return plan.Failure;
        }

        if (plan.Value is RoleChange.Unchanged)
        {
            return new RoleOutcome(
                await ReadMemberAsync(connection, change.ConversationId, personId, cancellationToken), Message: null);
        }

        var (seq, version, _) = await AllocateSeqAsync(connection, change.ConversationId, 0, cancellationToken);
        var message = await InsertMessageAsync(connection, change, seq, cancellationToken);
        Dictionary<Guid, string> roles = new() { [personId] = role };
        if (plan.Value is RoleChange.Transfer)
        {
            roles.Add(change.ActorId, Roster.RoleOfPreviousOwner);
        }

        await using (var update = CreateCommand(connection, ChangeRoles, change.ConversationId))
        {
            update.Parameters.AddWithValue("person", personId);
            update.Parameters.AddWithValue("role", role);
            update.Parameters.AddWithValue("other_role", Roster.RoleOfPreviousOwner);
            update.Parameters.AddWithValue("people", roles.Keys.ToArray());
            EnsureChanged(roles.Count, await update.ExecuteNonQueryAsync(cancellationToken));
        }

        await MarkReadAsync(connection, change, seq, cancellationToken);
        foreach (var (user, newRole) in roles)
        {
            await outbox.AddAsync(
                new OutboxEvent(_roleChanged, change.ConversationId, change.WorkspaceId, new MemberRoleChangedV1(
                    change.ConversationId, user, newRole, change.ActorId, seq, version)),
                transaction,
                cancellationToken);
        }

        await outbox.AddAsync(
            SystemMessageRows.ToEvent(message, change.WorkspaceId, version), transaction, cancellationToken);
        await audit.WriteAsync(auditEntry, transaction, cancellationToken);
        var member = await ReadMemberAsync(connection, change.ConversationId, personId, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return new RoleOutcome(member, message);
    }

    private async Task<Message> AddAsync(
        NpgsqlConnection connection,
        DbTransaction transaction,
        MembershipChange change,
        IReadOnlyList<Guid> people,
        CancellationToken cancellationToken)
    {
        var (seq, version, _) = await AllocateSeqAsync(
            connection, change.ConversationId, people.Count, cancellationToken);
        var message = await InsertMessageAsync(connection, change, seq, cancellationToken);
        await using (var open = CreateCommand(connection, OpenWindows, change.ConversationId))
        {
            open.Parameters.AddWithValue("workspace", change.WorkspaceId);
            open.Parameters.AddWithValue("seq", seq);
            open.Parameters.AddWithValue("people", people);
            EnsureChanged(people.Count, await open.ExecuteNonQueryAsync(cancellationToken));
        }

        await MarkReadAsync(connection, change, seq, cancellationToken);
        await outbox.AddAsync(
            new OutboxEvent(_memberAdded, change.ConversationId, change.WorkspaceId, new MemberAddedV1(
                change.ConversationId, people, change.ActorId, seq, version)),
            transaction,
            cancellationToken);
        await outbox.AddAsync(
            SystemMessageRows.ToEvent(message, change.WorkspaceId, version), transaction, cancellationToken);
        return message;
    }

    private async Task<Roster?> LockAsync(
        NpgsqlConnection connection, MembershipChange change, IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        var roster = await ReadRosterAsync(
            connection, LockConversation, change.ConversationId, change.WorkspaceId, [change.ActorId, .. people], cancellationToken);
        metrics.RecordLockWait(time.GetElapsedTime(started));
        return roster;
    }

    /// <summary>
    /// Two statements, not a join: with the lock, the second one starts after the wait and sees what the previous holder
    /// has committed.
    /// </summary>
    private static async Task<Roster?> ReadRosterAsync(
        NpgsqlConnection connection,
        string readConversation,
        Guid conversationId,
        Guid workspaceId,
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken)
    {
        string kind;
        int memberCount;
        await using (var command = CreateCommand(connection, readConversation, conversationId))
        {
            command.Parameters.AddWithValue("workspace", workspaceId);
            await using var row = await command.ExecuteReaderAsync(cancellationToken);
            if (!await row.ReadAsync(cancellationToken))
            {
                return null;
            }

            (kind, memberCount) = (row.GetString(0), row.GetInt32(1));
        }

        await using var read = CreateCommand(connection, ReadPeople, conversationId);
        read.Parameters.AddWithValue("people", userIds.ToArray());
        await using var rows = await read.ExecuteReaderAsync(cancellationToken);
        var people = new Dictionary<Guid, MemberState>();
        while (await rows.ReadAsync(cancellationToken))
        {
            people.Add(rows.GetGuid(0), new MemberState(rows.GetString(1), rows.GetBoolean(2)));
        }

        return new Roster(kind, memberCount, people);
    }

    private static async Task<(long Seq, long MembershipVersion, bool IsArchived)> AllocateSeqAsync(
        NpgsqlConnection connection, Guid conversationId, int difference, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, AllocateSeq, conversationId);
        command.Parameters.AddWithValue("difference", difference);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetBoolean(2));
    }

    private static async Task<Member> ReadMemberAsync(
        NpgsqlConnection connection, Guid conversationId, Guid personId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, ReadMember, conversationId);
        command.Parameters.AddWithValue("person", personId);
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        await row.ReadAsync(cancellationToken);
        return ToMember(row);
    }

    private static Member ToMember(NpgsqlDataReader row) =>
        new(row.GetGuid(0), row.GetString(1), row.GetString(2), row.GetDateTime(3));

    private static Task<Message> InsertMessageAsync(
        NpgsqlConnection connection, MembershipChange change, long seq, CancellationToken cancellationToken) =>
        SystemMessageRows.InsertAsync(
            connection, change.WorkspaceId, change.ActorId, seq, change.MessageId, change.Message!, cancellationToken);

    private static async Task MarkReadAsync(
        NpgsqlConnection connection, MembershipChange change, long seq, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, MarkReadByActor, change.ConversationId);
        command.Parameters.AddWithValue("seq", seq);
        command.Parameters.AddWithValue("actor", change.ActorId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The lock makes a difference impossible. If there is one, nothing is stored.</summary>
    private static void EnsureChanged(int expected, int actual)
    {
        if (actual != expected)
        {
            throw new InvalidOperationException($"{actual} memberships were changed instead of {expected}.");
        }
    }

    private static NpgsqlCommand CreateCommand(NpgsqlConnection connection, string sql, Guid conversationId)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("conversation", conversationId);
        return command;
    }
}
