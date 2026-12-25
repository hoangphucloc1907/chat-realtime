using System.Net;
using System.Text.Json;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ChatCore.IntegrationTests;

/// <summary>FR-095, SEC-130: who did what to which object, when, and from where; written once and never changed.</summary>
public sealed class AT_FR095_AuditLog(Cluster cluster) : IClassFixture<Cluster>
{
    private static readonly RequestOrigin _origin = new(IPAddress.Parse("203.0.113.7"), "Mozilla/5.0 (Test)");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => new(_entries.Keys);

    private static readonly Guid _user = Cluster.NewId();
    private static readonly Guid _session = Cluster.NewId();
    private static readonly Guid _device = Cluster.NewId();

    private static readonly Dictionary<string, AuditEntry> _entries = new()
    {
        ["auth.login.succeeded"] = IdentityAudit.SignInSucceeded(Cluster.WorkspaceId, _user, _session, _device, _origin),
        ["auth.login.failed"] = IdentityAudit.SignInFailed(Cluster.WorkspaceId, _user, SignInFailure.WrongPassword, _origin),
        ["auth.password.changed"] = IdentityAudit.PasswordChanged(Cluster.WorkspaceId, _user, _origin),
        ["auth.password.change_failed"] = IdentityAudit.PasswordChangeFailed(Cluster.WorkspaceId, _user, _session, _origin),
        ["auth.password.reset"] = IdentityAudit.PasswordReset(Cluster.WorkspaceId, _user, _origin),
        ["auth.session.revoked"] = IdentityAudit.SessionRevoked(
            Cluster.WorkspaceId, _user, _session, SessionRevocation.RemoteLogout, _origin),
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Given_a_sensitive_action_stores_who_what_when_and_from_where(string action)
    {
        var before = TimeProvider.System.GetUtcNow();

        var id = await WriteAsync(_entries[action]);

        var row = await ReadAsync(id);
        Assert.Equal(action, row.GetProperty("action").GetString());
        Assert.Equal(Cluster.WorkspaceId, row.GetProperty("workspace_id").GetGuid());
        Assert.Equal("user", row.GetProperty("actor_type").GetString());
        if (action is not ("auth.login.failed" or "auth.password.change_failed"))
        {
            Assert.Equal(_user, row.GetProperty("actor_id").GetGuid());
        }

        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("target_type").ValueKind);
        Assert.Equal("203.0.113.7", row.GetProperty("ip").GetString());
        Assert.Equal("Mozilla/5.0 (Test)", row.GetProperty("user_agent").GetString());
        Assert.InRange(
            row.GetProperty("occurred_at").GetDateTimeOffset(), before.AddSeconds(-5), before.AddMinutes(1));
    }

    [Fact]
    public async Task Failed_sign_in_names_the_account_as_the_target_and_not_as_the_actor()
    {
        var row = await ReadAsync(await WriteAsync(_entries["auth.login.failed"]));

        Assert.Equal(JsonValueKind.Null, row.GetProperty("actor_id").ValueKind);
        Assert.Equal(_user, row.GetProperty("target_id").GetGuid());
    }

    [Theory]
    [InlineData("Logout", "user", true)]
    [InlineData("RemoteLogout", "user", true)]
    [InlineData("PasswordChanged", "user", true)]
    [InlineData("ReuseDetected", "system", false)]
    [InlineData("LimitExceeded", "system", false)]
    [InlineData("AccountDeleted", "system", false)]
    [InlineData("AccountLocked", "admin", false)]
    public async Task Revoked_session_names_the_one_who_ended_it(string reason, string actorType, bool byOwner)
    {
        var administrator = reason == "AccountLocked" ? Cluster.NewId() : (Guid?)null;

        var id = await WriteAsync(IdentityAudit.SessionRevoked(
            Cluster.WorkspaceId, _user, _session, Enum.Parse<SessionRevocation>(reason), _origin, administrator));

        var row = await ReadAsync(id);
        Assert.Equal(actorType, row.GetProperty("actor_type").GetString());
        Assert.Equal(
            byOwner ? _user : administrator,
            row.GetProperty("actor_id").ValueKind == JsonValueKind.Null ? null : row.GetProperty("actor_id").GetGuid());
        Assert.Equal(_user, row.GetProperty("metadata").GetProperty("user_id").GetGuid());
    }

    [Fact]
    public void Lock_without_the_administrator_is_refused()
    {
        Assert.Throws<ArgumentException>(() => IdentityAudit.SessionRevoked(
            Cluster.WorkspaceId, _user, _session, SessionRevocation.AccountLocked, _origin));
    }

    [Fact]
    public async Task Failed_sign_in_with_an_unknown_account_names_nobody()
    {
        // What was typed may be the e-mail address or even the password of someone, so it is not stored.
        var id = await WriteAsync(
            IdentityAudit.SignInFailed(Cluster.WorkspaceId, user: null, SignInFailure.UnknownAccount, _origin));

        var row = await ReadAsync(id);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("actor_id").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("target_id").ValueKind);
        Assert.Equal("""{"reason": "unknown_account"}""", await MetadataAsync(id));
    }

    [Fact]
    public async Task Entry_is_stored_only_together_with_the_action_it_describes()
    {
        var before = await CountAsync();

        await WriteAsync(_entries["auth.password.changed"], commit: false);

        Assert.Equal(before, await CountAsync());
    }

    [Theory]
    [InlineData("UPDATE platform.audit_logs SET action = 'x'")]
    [InlineData("UPDATE platform.audit_logs SET metadata = '{}' WHERE false")]
    [InlineData("DELETE FROM platform.audit_logs")]
    [InlineData("TRUNCATE platform.audit_logs")]
    [InlineData("DROP TABLE platform.audit_logs")]
    [InlineData("ALTER TABLE platform.audit_logs DISABLE TRIGGER ALL")]
    [InlineData("INSERT INTO platform.audit_logs SELECT * FROM platform.audit_logs LIMIT 1 ON CONFLICT (id) DO UPDATE SET action = 'x'")]
    [InlineData("SET ROLE app_maintenance")]
    [InlineData("SET ROLE app_migrator")]
    public async Task Application_cannot_change_or_delete_an_entry(string sql)
    {
        await WriteAsync(_entries["auth.login.succeeded"]);
        var before = await CountAsync();
        // The connection of the running application, with its own sign-in.
        var application = cluster.Api.Services.GetRequiredService<NpgsqlDataSource>();
        await using var command = application.CreateCommand(sql);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        Assert.Equal(before, await CountAsync());
    }

    [Fact]
    public async Task Application_cannot_give_itself_the_right_to_change_an_entry()
    {
        var application = cluster.Api.Services.GetRequiredService<NpgsqlDataSource>();
        // PostgreSQL answers this with a warning only.
        await using var grant = application.CreateCommand("GRANT ALL ON platform.audit_logs TO app_rw");
        await grant.ExecuteNonQueryAsync(Token);
        await using var update = application.CreateCommand("UPDATE platform.audit_logs SET action = 'x'");

        var error = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Token));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public void Details_have_no_way_to_take_text()
    {
        // A token, a password or an address is text, whatever it looks like.
        var parameters = typeof(AuditDetails).GetMethods()
            .Where(method => method.DeclaringType == typeof(AuditDetails) && method.Name.StartsWith("Add", StringComparison.Ordinal))
            .Select(method => method.GetParameters()[1].ParameterType)
            .ToArray();

        Assert.NotEmpty(parameters);
        Assert.All(parameters, type => Assert.True(
            type == typeof(Guid) || type == typeof(long) || type == typeof(bool) || type.IsGenericParameter, type.Name));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuditDetails().AddCode("reason", (SignInFailure)99));
    }

    [Fact]
    public async Task User_agent_is_cut_and_cannot_forge_log_lines()
    {
        var origin = new RequestOrigin(null, "evil\r\n\0agent " + new string('x', 1_000));

        var id = await WriteAsync(IdentityAudit.PasswordChanged(Cluster.WorkspaceId, _user, origin));

        var agent = (await ReadAsync(id)).GetProperty("user_agent").GetString()!;
        Assert.Equal(256, agent.Length);
        Assert.StartsWith("evilagent xxx", agent, StringComparison.Ordinal);
    }

    private async Task<Guid> WriteAsync(AuditEntry entry, bool commit = true)
    {
        var services = cluster.Api.Services;
        await using var connection = await services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        var id = await services.GetRequiredService<IAuditLog>().WriteAsync(entry, transaction, Token);
        if (commit)
        {
            await transaction.CommitAsync(Token);
        }

        return id;
    }

    private async Task<JsonElement> ReadAsync(Guid id) => JsonDocument.Parse(
        (await PostgreSqlFixture.QueryAsync<string>(
            cluster.AdminConnectionString,
            $"SELECT row_to_json(a)::text FROM (SELECT *, host(ip) AS ip FROM platform.audit_logs WHERE id = '{id}') a",
            Token))!).RootElement;

    private Task<string?> MetadataAsync(Guid id) => PostgreSqlFixture.QueryAsync<string>(
        cluster.AdminConnectionString, $"SELECT metadata::text FROM platform.audit_logs WHERE id = '{id}'", Token);

    private Task<long> CountAsync() => PostgreSqlFixture.QueryAsync<long>(
        cluster.AdminConnectionString, "SELECT count(*) FROM platform.audit_logs", Token);
}
