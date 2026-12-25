using Npgsql;

namespace ChatCore.IntegrationTests;

/// <summary>
/// Everybody from <see cref="User.Create"/> has a complete account; an ID from <see cref="TestSystem.NewId"/> belongs to
/// nobody. The account is stored before the next request of the test, because only a system has a database.
/// </summary>
internal static class People
{
    private static readonly Dictionary<string, List<Guid>> _created = [];

    // One list per collection, so that classes that run at the same time do not get each other's people.
    // Null in code that a host runs for a test, such as a replaced port.
    private static string? Collection => TestContext.Current.TestCollection?.UniqueID;

    public static void Add(Guid id)
    {
        var collection = Collection
            ?? throw new InvalidOperationException("Create people in the test, not in code that a host runs for it.");
        lock (_created)
        {
            if (!_created.TryGetValue(collection, out var people))
            {
                _created.Add(collection, people = []);
            }

            people.Add(id);
        }
    }

    /// <summary>Everybody who was created after the first <paramref name="known"/> people.</summary>
    public static Guid[] After(int known)
    {
        lock (_created)
        {
            return Collection is { } collection && _created.TryGetValue(collection, out var people)
                ? [.. people.Skip(known)]
                : [];
        }
    }

    public static async Task StoreAsync(string adminConnectionString, Guid[] people)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO identity.users (id, workspace_id, status, email, email_verified_at, username, display_name)
            SELECT id, @workspace, 'active', id || '@example.test', now(), replace(id::text, '-', ''), 'Person ' || right(id::text, 4)
              FROM unnest(@people) AS id
            """,
            connection);
        command.Parameters.AddWithValue("workspace", TestSystem.WorkspaceId);
        command.Parameters.AddWithValue("people", people);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}

/// <summary>Stores the accounts of new people before a request is sent.</summary>
internal sealed class PeopleHandler(Func<Task> storePeople) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await storePeople();
        return await base.SendAsync(request, cancellationToken);
    }
}
