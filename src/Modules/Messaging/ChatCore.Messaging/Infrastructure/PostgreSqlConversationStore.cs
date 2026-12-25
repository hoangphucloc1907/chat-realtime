using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Outbox;
using ChatCore.Platform.Results;
using Npgsql;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlConversationStore(
    NpgsqlDataSource dataSource, IIdempotencyKeys idempotency, IOutboxWriter outbox) : IConversationStore
{
    private const string Group = "group";
    private const string Direct = "direct";

    // The first message is stored in the same transaction, and nobody else can see the group before its commit. So seq 1
    // needs no allocation, and every later message continues from last_seq (INV-10).
    private const long FirstSeq = 1;
    private const long FirstMembershipVersion = 1;
    private static readonly EventType _conversationCreated = EventType.Parse(ConversationCreatedV1.EventType);
    private static readonly EventType _memberAdded = EventType.Parse(MemberAddedV1.EventType);

    private const string InsertConversation = """
        INSERT INTO messaging.conversations
          (id, workspace_id, kind, title, created_by, last_seq, membership_version, member_count)
        VALUES (@conversation, @workspace, 'group', @title, @owner, @seq, @membership_version, 1 + cardinality(@others))
        RETURNING last_activity_at
        """;

    // Everyone can read the first message (joined_at_seq 0). The owner has read it, like the sender of any other
    // message (BR-013).
    private const string InsertMembers = """
        INSERT INTO messaging.conversation_members
          (conversation_id, user_id, workspace_id, role, joined_at_seq, last_delivered_seq, last_read_seq)
        SELECT @conversation, @owner, @workspace, 'owner', 0, @seq, @seq
         UNION ALL
        SELECT @conversation, member, @workspace, 'member', 0, 0, 0 FROM unnest(@others) AS member
        """;

    // If another transaction is storing the same pair, this waits for its end: committed → no row, rolled back → goes on.
    private const string InsertDirect = """
        INSERT INTO messaging.conversations
          (id, workspace_id, kind, direct_key, created_by, membership_version, member_count)
        VALUES (@conversation, @workspace, 'direct', @key, @creator, @membership_version, 2)
        ON CONFLICT (workspace_id, direct_key) WHERE direct_key IS NOT NULL DO NOTHING
        """;

    // Both have the same rights (INV-15). There is no system message, so nothing has been read or can be.
    private const string InsertDirectMembers = """
        INSERT INTO messaging.conversation_members (conversation_id, user_id, workspace_id, joined_at_seq)
        VALUES (@conversation, @creator, @workspace, 0), (@conversation, @peer, @workspace, 0)
        """;

    private const string FindDirect =
        "SELECT id FROM messaging.conversations WHERE workspace_id = @workspace AND direct_key = @key";

    public async Task<Guid?> FindDirectAsync(
        Guid workspaceId, Guid one, Guid other, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(FindDirect);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("key", DirectKey.For(one, other));
        return (Guid?)await command.ExecuteScalarAsync(cancellationToken);
    }

    public async Task<DirectCreation> CreateDirectAsync(NewDirect direct, CancellationToken cancellationToken)
    {
        await using (var connection = await dataSource.OpenConnectionAsync(cancellationToken))
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var insert = new NpgsqlCommand(InsertDirect, connection);
            insert.Parameters.AddWithValue("conversation", direct.Id);
            insert.Parameters.AddWithValue("workspace", direct.WorkspaceId);
            insert.Parameters.AddWithValue("key", DirectKey.For(direct.CreatorId, direct.PeerId));
            insert.Parameters.AddWithValue("creator", direct.CreatorId);
            insert.Parameters.AddWithValue("membership_version", FirstMembershipVersion);
            if (await insert.ExecuteNonQueryAsync(cancellationToken) == 1)
            {
                await using var members = new NpgsqlCommand(InsertDirectMembers, connection);
                members.Parameters.AddWithValue("conversation", direct.Id);
                members.Parameters.AddWithValue("workspace", direct.WorkspaceId);
                members.Parameters.AddWithValue("creator", direct.CreatorId);
                members.Parameters.AddWithValue("peer", direct.PeerId);
                await members.ExecuteNonQueryAsync(cancellationToken);
                await outbox.AddAsync(
                    new OutboxEvent(_conversationCreated, direct.Id, direct.WorkspaceId, new ConversationCreatedV1(
                        direct.Id, Direct, direct.CreatorId, [direct.CreatorId, direct.PeerId])),
                    transaction,
                    cancellationToken);
                // Not the token of the request, as for every message (CG-31).
                await transaction.CommitAsync(CancellationToken.None);
                return new DirectCreation(direct.Id, IsCreated: true);
            }
        }

        // A new statement, which sees what the other transaction has committed. Conversations are never deleted.
        var existing = await FindDirectAsync(direct.WorkspaceId, direct.CreatorId, direct.PeerId, cancellationToken);
        return new DirectCreation(
            existing ?? throw new InvalidOperationException("The conversation of the pair exists, but was not found."),
            IsCreated: false);
    }

    public async Task<Result<GroupCreation>> CreateGroupAsync(
        NewGroup group,
        IdempotentRequest? request,
        Func<InboxEntry, StoredResponse> respond,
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

            if (earlier.Value is { } response)
            {
                return new GroupCreation(response, FirstMessage: null);
            }
        }

        var createdAt = await InsertConversationAsync(connection, group, cancellationToken);
        await InsertMembersAsync(connection, group, cancellationToken);
        var message = await SystemMessageRows.InsertAsync(
            connection, group.WorkspaceId, group.OwnerId, FirstSeq, group.FirstMessageId, group.FirstMessage, cancellationToken);
        foreach (var outboxEvent in ToEvents(group, message))
        {
            await outbox.AddAsync(outboxEvent, transaction, cancellationToken);
        }

        var created = new GroupCreation(respond(ToEntryOfOwner(group, message, createdAt)), message);
        if (request is not null)
        {
            await idempotency.CompleteAsync(request, created.Response, transaction, cancellationToken);
        }

        // Not the token of the request, as for every message (CG-31).
        await transaction.CommitAsync(CancellationToken.None);
        return created;
    }

    private static async Task<DateTime> InsertConversationAsync(
        NpgsqlConnection connection, NewGroup group, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, InsertConversation, group);
        command.Parameters.AddWithValue("title", group.Title);
        command.Parameters.AddWithValue("membership_version", FirstMembershipVersion);
        command.Parameters.AddWithValue("others", group.OtherMemberIds);
        return (DateTime)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task InsertMembersAsync(
        NpgsqlConnection connection, NewGroup group, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, InsertMembers, group);
        command.Parameters.AddWithValue("others", group.OtherMemberIds);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static NpgsqlCommand CreateCommand(NpgsqlConnection connection, string sql, NewGroup group)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("conversation", group.Id);
        command.Parameters.AddWithValue("workspace", group.WorkspaceId);
        command.Parameters.AddWithValue("owner", group.OwnerId);
        command.Parameters.AddWithValue("seq", FirstSeq);
        return command;
    }

    private static IEnumerable<OutboxEvent> ToEvents(NewGroup group, Message message)
    {
        Guid[] members = [group.OwnerId, .. group.OtherMemberIds];
        yield return new OutboxEvent(
            _conversationCreated,
            group.Id,
            group.WorkspaceId,
            new ConversationCreatedV1(group.Id, Group, group.OwnerId, members));
        yield return new OutboxEvent(
            _memberAdded,
            group.Id,
            group.WorkspaceId,
            new MemberAddedV1(group.Id, members, group.OwnerId, FirstSeq, FirstMembershipVersion));
        yield return SystemMessageRows.ToEvent(message, group.WorkspaceId, FirstMembershipVersion);
    }

    /// <summary>The same as the inbox shows after the commit.</summary>
    private static InboxEntry ToEntryOfOwner(NewGroup group, Message message, DateTime createdAt) => new(
        group.Id,
        Group,
        group.Title,
        AvatarAttachmentId: null,
        Status: "active",
        MemberCount: 1 + group.OtherMemberIds.Count,
        LastSeq: FirstSeq,
        LastModSeq: 0,
        FirstMembershipVersion,
        Role: "owner",
        MemberType: "user",
        JoinedAtSeq: 0,
        LeftAtSeq: null,
        LastReadSeq: FirstSeq,
        LastDeliveredSeq: FirstSeq,
        MutedUntil: null,
        PinnedAt: null,
        ArchivedAt: null,
        RequestState: "none",
        new InboxPosition(IsPinned: false, new DateTimeOffset(createdAt), group.Id),
        message);
}
