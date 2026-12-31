using ChatCore.Messaging.Contracts;
using Npgsql;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlMembershipQuery(NpgsqlDataSource dataSource) : IMembershipQuery
{
    private const string FindSharing = """
        SELECT DISTINCT other.user_id
          FROM messaging.conversation_members me
          JOIN messaging.conversation_members other USING (conversation_id)
         WHERE me.user_id = @id AND other.user_id <> @id
           AND me.left_at_seq IS NULL AND me.request_state NOT IN ('pending', 'declined')
           AND other.left_at_seq IS NULL AND other.request_state NOT IN ('pending', 'declined')
        """;

    private const string FindMembers =
        "SELECT user_id FROM messaging.conversation_members WHERE conversation_id = @id AND left_at_seq IS NULL";

    public Task<IReadOnlyCollection<Guid>> FindPeopleSharingAsync(Guid userId, CancellationToken cancellationToken) =>
        ReadAsync(FindSharing, userId, cancellationToken);

    public Task<IReadOnlyCollection<Guid>> FindMembersAsync(Guid conversationId, CancellationToken cancellationToken) =>
        ReadAsync(FindMembers, conversationId, cancellationToken);

    private async Task<IReadOnlyCollection<Guid>> ReadAsync(string sql, Guid id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var people = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken))
        {
            people.Add(reader.GetGuid(0));
        }

        return people;
    }
}
