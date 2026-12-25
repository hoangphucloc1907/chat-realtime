using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

internal sealed class PostgreSqlUserDirectory(NpgsqlDataSource database) : IUserDirectory, IUsernameLookup
{
    private const string Select =
        "SELECT id, kind, status, username::text, display_name, avatar_attachment_id FROM identity.users";

    public async Task<IReadOnlyDictionary<Guid, DirectoryEntry>> FindAsync(
        Guid workspaceId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        var entries = new Dictionary<Guid, DirectoryEntry>(userIds.Count);
        if (userIds.Count == 0)
        {
            return entries;
        }

        await using var command = database.CreateCommand(
            $"{Select} WHERE id = ANY(@users) AND workspace_id = @workspace AND status <> 'unverified'");
        command.Parameters.AddWithValue("users", userIds.ToArray());
        command.Parameters.AddWithValue("workspace", workspaceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var entry = Read(reader);
            entries.Add(entry.User.Id, entry);
        }

        return entries;
    }

    public async Task<UserPublic?> FindActiveAsync(
        Guid workspaceId, string username, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            $"""
            {Select} WHERE workspace_id = @workspace AND username OPERATOR(extensions.=) @username::extensions.citext
               AND status = 'active'
            """);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("username", username);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader).User : null;
    }

    private static DirectoryEntry Read(NpgsqlDataReader row)
    {
        var (id, kind) = (row.GetGuid(0), row.GetString(1));
        var status = IdentityDbContext.FromColumn(row.GetString(2));
        return new DirectoryEntry(
            // Not what is still in the row, so that nothing shows up again if the erasure has left something behind.
            status is UserStatus.Deleted
                ? UserPublic.DeletedUser(id, kind)
                : new UserPublic(
                    id,
                    kind,
                    row.IsDBNull(3) ? null : row.GetString(3),
                    row.GetString(4),
                    row.IsDBNull(5) ? null : row.GetGuid(5),
                    Deleted: false),
            status is UserStatus.Active);
    }
}
