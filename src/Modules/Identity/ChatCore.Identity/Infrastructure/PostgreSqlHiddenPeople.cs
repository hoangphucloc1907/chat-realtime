using ChatCore.Identity.Contracts;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

internal sealed class PostgreSqlHiddenPeople(NpgsqlDataSource database) : IHiddenPeople
{
    private const string FindVisible = """
        SELECT id FROM identity.users
         WHERE id = ANY(@users) AND NOT presence_hidden AND status NOT IN ('unverified', 'deleted')
        """;

    public async Task<IReadOnlySet<Guid>> FindAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        // Begins with everybody, so that an account that is not found counts as hidden.
        var hidden = userIds.ToHashSet();
        await using var command = database.CreateCommand(FindVisible);
        command.Parameters.AddWithValue("users", hidden.ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            hidden.Remove(reader.GetGuid(0));
        }

        return hidden;
    }
}
