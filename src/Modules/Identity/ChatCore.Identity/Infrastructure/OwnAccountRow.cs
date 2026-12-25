using ChatCore.Identity.Application.Ports;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

/// <summary>Reads an <see cref="OwnAccount"/> in handwritten SQL.</summary>
internal static class OwnAccountRow
{
    /// <summary>The first columns of a SELECT in which u is identity.users.</summary>
    public const string Columns = """
        u.id, u.workspace_id, u.status, u.email::text, u.email_verified_at IS NOT NULL, u.username::text,
        coalesce(u.display_name, ''), u.avatar_attachment_id, u.locale, u.presence_hidden, u.push_preview_enabled,
        u.platform_role = 'admin',
        coalesce((SELECT totp_enabled_at IS NOT NULL FROM identity.credentials WHERE user_id = u.id), false)
        """;

    public const int Count = 13;

    public static OwnAccount Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        IdentityDbContext.FromColumn(reader.GetString(2)),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.GetBoolean(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetGuid(7),
        reader.GetString(8),
        reader.GetBoolean(9),
        reader.GetBoolean(10),
        reader.GetBoolean(11),
        reader.GetBoolean(12));
}
