using System.Data.Common;
using System.Net;
using System.Text.Json;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Platform.Audit;

internal sealed class PostgreSqlAuditLog(TimeProvider time) : IAuditLog
{
    private const int MaxUserAgentLength = 256;

    // occurred_at comes from the clock of the database, like created_at everywhere else (ADR-0007 §6).
    private const string Insert = """
        INSERT INTO platform.audit_logs
          (id, workspace_id, actor_id, actor_type, action, target_type, target_id, ip, user_agent, metadata)
        VALUES (@id, @workspace, @actor, @actor_type, @action, @target_type, @target, @ip, @user_agent, @metadata)
        """;

    public async Task<Guid> WriteAsync(
        AuditEntry entry, DbTransaction transaction, CancellationToken cancellationToken)
    {
        var id = UuidV7.Create(time);
        await using var command = new NpgsqlCommand(
            Insert, (NpgsqlConnection)transaction.Connection!, (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("workspace", entry.WorkspaceId);
        command.Parameters.AddWithValue("actor", NpgsqlDbType.Uuid, OrNull(entry.ActorId));
        command.Parameters.AddWithValue("actor_type", entry.ActorType switch
        {
            ActorType.User => "user",
            ActorType.Admin => "admin",
            ActorType.System => "system",
            _ => throw new ArgumentOutOfRangeException(nameof(entry)),
        });
        command.Parameters.AddWithValue("action", entry.Action);
        command.Parameters.AddWithValue("target_type", entry.TargetType);
        command.Parameters.AddWithValue("target", NpgsqlDbType.Uuid, OrNull(entry.TargetId));
        command.Parameters.AddWithValue("ip", NpgsqlDbType.Inet, OrNull(Normalise(entry.Origin.Address)));
        command.Parameters.AddWithValue("user_agent", NpgsqlDbType.Text, OrNull(Clean(entry.Origin.UserAgent)));
        command.Parameters.AddWithValue(
            "metadata",
            NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(entry.Details?.Values ?? new Dictionary<string, object>(), WireJson.Options));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return id;
    }

    /// <summary>Kestrel listens on IPv6 and shows an IPv4 client as ::ffff:203.0.113.7.</summary>
    private static IPAddress? Normalise(IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;

    /// <summary>The client chooses this text, so it is short and has no control characters.</summary>
    private static string? Clean(string? userAgent)
    {
        if (string.IsNullOrEmpty(userAgent))
        {
            return null;
        }

        var text = string.Concat(userAgent.Where(character => character is >= ' ' and <= '~'));
        return text.Length > MaxUserAgentLength ? text[..MaxUserAgentLength] : text;
    }

    private static object OrNull(object? value) => value ?? DBNull.Value;
}
