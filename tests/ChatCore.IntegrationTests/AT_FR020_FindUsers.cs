using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>FR-020, BR-001, BR-003, BR-024: finding a person by the exact username (flow F18).</summary>
public sealed class AT_FR020_FindUsers(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Given_the_exact_username_in_any_case_the_person_is_shown_with_public_data_only()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var name = await RenameAsync(bob, "lan");

        foreach (var typed in new[] { name, name.ToUpperInvariant() })
        {
            using var response = await LookupAsync(alice, typed);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var found = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
            Assert.Equal(bob.Id, found.GetProperty("id").GetGuid());
            Assert.Equal(name, found.GetProperty("username").GetString());
            Assert.Equal($"Person {bob.Id.ToString()[^4..]}", found.GetProperty("display_name").GetString());
            Assert.Equal(
                ["avatar_attachment_id", "deleted", "display_name", "id", "kind", "username"],
                found.EnumerateObject().Select(field => field.Name).Order());
        }
    }

    [Fact]
    public async Task Everybody_who_cannot_be_found_gets_the_same_answer()
    {
        var (alice, bob, previous) = (User.Create(), User.Create(), User.Create());
        var name = await RenameAsync(bob, "minh");
        var held = await RenameAsync(previous, "held");
        await cluster.ExecuteAsync($"UPDATE identity.users SET username_changed_at = NULL WHERE id = '{previous.Id}'");
        await RenameAsync(previous, "next");
        Assert.Equal(1, await cluster.CountAsync($"identity.username_holds WHERE username = '{held}'"));
        List<(string Case, string Username)> hidden =
        [
            ("unknown", $"{name}x"), ("beginning", name[..^1]), ("end", name[1..]), ("pattern", $"{name[..^1]}%"),
            ("any character", $"{name[..^1]}_"), ("space", $" {name}"), ("email", $"{name}@example.test"),
            ("NUL", $"{name}\0"), ("too long", new string('a', 5000)), ("held", held),
        ];
        foreach (var status in new[] { "unverified", "locked", "pending_deletion", "deleted" })
        {
            var person = User.Create();
            await cluster.SetStatusAsync(person, status);
            hidden.Add((status, person.Username));
        }

        var answers = new List<string>();
        foreach (var (_, username) in hidden)
        {
            using var response = await LookupAsync(alice, username);
            var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
            answers.Add($"{(int)response.StatusCode} {string.Join(' ', problem.EnumerateObject()
                .Where(field => field.Name != "trace_id").Select(field => $"{field.Name}={field.Value}"))}");
        }

        Assert.StartsWith("404 ", answers[0], StringComparison.Ordinal);
        Assert.All(hidden.Zip(answers), item => Assert.True(item.Second == answers[0], $"{item.First.Case}: {item.Second}"));
        using var found = await LookupAsync(alice, name);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
    }

    [Fact]
    public async Task Person_of_another_workspace_is_not_found()
    {
        var (alice, stranger) = (User.Create(), User.Create());
        await cluster.StorePeopleAsync();
        await cluster.MoveToAnotherWorkspaceAsync(stranger);

        using var response = await LookupAsync(alice, stranger.Username);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_username_or_a_sign_in_nothing_is_looked_up()
    {
        var alice = User.Create();
        using var missing = await cluster.GetAsync(alice, "/v1/users/lookup");
        using var empty = await LookupAsync(alice, "");
        using var anonymous = await LookupAsync(null, alice.Username);

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task BR025_thirty_lookups_per_minute_and_user_whether_they_find_somebody_or_not()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(async index =>
        {
            using var response = await LookupAsync(alice, (index % 3) switch { 0 => bob.Username, 1 => "nobody", _ => "%" });
            return response.StatusCode;
        }));

        using var rejected = await LookupAsync(alice, bob.Username);
        using var other = await LookupAsync(bob, alice.Username);

        // The bucket refills by one every two seconds.
        Assert.InRange(answers.Count(status => status != HttpStatusCode.TooManyRequests), 30, 35);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        if (rejected.StatusCode != HttpStatusCode.OK)
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.NotNull(rejected.Headers.RetryAfter);
        }
    }

    [Fact]
    public async Task Given_the_flag_is_off_nobody_is_found()
    {
        await using var api = cluster.Start("api", ("Features:users.lookup", "false"));
        var (alice, bob) = (User.Create(), User.Create());

        using var response = await LookupAsync(alice, bob.Username, api);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Gives the person a username of their own through the API.</summary>
    private async Task<string> RenameAsync(User person, string prefix)
    {
        var name = $"{prefix}.{Guid.CreateVersion7(TimeProvider.System.GetUtcNow()).ToString("N")[^12..]}";
        using var response = await cluster.CallAsync(HttpMethod.Put, "/v1/me/username", person, new { username = name });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return name;
    }

    private Task<HttpResponseMessage> LookupAsync(User? caller, string username, RoleHost? api = null) =>
        cluster.GetAsync(caller, $"/v1/users/lookup?username={Uri.EscapeDataString(username)}", api);
}
