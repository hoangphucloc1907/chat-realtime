using ChatCore.Identity.Domain;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// Usernames that were given up and that nobody else can have yet (BR-001). Every transaction that gives a username to
/// somebody calls <see cref="TakeAsync"/> after it has written identity.users, never before: the unique index has then
/// waited for whoever is giving the username up at this moment, so their hold is visible.
/// </summary>
internal static class UsernameHolds
{
    /// <summary>False when the username is held for somebody else; the transaction must then be rolled back.</summary>
    public static async Task<bool> TakeAsync(
        Guid workspace, Guid user, string username, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        // Two statements: the first removes a hold that has expired or belongs to the user, the second finds any other.
        await using var command = new NpgsqlCommand(
            """
            DELETE FROM identity.username_holds
             WHERE workspace_id = @workspace AND username OPERATOR(extensions.=) @username::extensions.citext
               AND (user_id = @user OR held_until <= clock_timestamp());
            SELECT NOT EXISTS (
              SELECT FROM identity.username_holds
               WHERE workspace_id = @workspace AND username OPERATOR(extensions.=) @username::extensions.citext)
            """,
            transaction.Connection,
            transaction);
        command.Parameters.AddWithValue("workspace", workspace);
        command.Parameters.AddWithValue("user", user);
        command.Parameters.AddWithValue("username", username);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>
    /// Holds the username that the user has just given up. A row can already exist only if the username was taken by a
    /// release that did not know holds.
    /// </summary>
    public static async Task AddAsync(
        Guid workspace, Guid user, string username, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO identity.username_holds (workspace_id, username, user_id, held_until)
            VALUES (@workspace, @username, @user, clock_timestamp() + @hold)
            ON CONFLICT (workspace_id, username) DO UPDATE
               SET user_id = excluded.user_id, held_until = excluded.held_until
            """,
            transaction.Connection,
            transaction);
        command.Parameters.AddWithValue("workspace", workspace);
        command.Parameters.AddWithValue("username", username);
        command.Parameters.AddWithValue("user", user);
        command.Parameters.AddWithValue("hold", Username.Hold);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
