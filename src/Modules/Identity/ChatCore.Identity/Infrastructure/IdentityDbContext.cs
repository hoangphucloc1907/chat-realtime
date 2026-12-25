using ChatCore.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ChatCore.Identity.Infrastructure;

// Rows, not domain objects: only the columns the code uses so far. Migrations are written by hand (data-model §7).
internal sealed class UserRow
{
    public Guid Id { get; init; }

    public UserStatus Status { get; init; }

    public Guid WorkspaceId { get; init; }

    public string? Email { get; init; }

    public DateTimeOffset? EmailVerifiedAt { get; init; }

    public string? Username { get; init; }

    /// <summary>Null until the registration is completed.</summary>
    public string? DisplayName { get; init; }

    public string Locale { get; init; } = "";

    public DateTimeOffset UpdatedAt { get; init; }
}

internal sealed class VerificationTokenRow
{
    public const string VerifyEmail = "email_verify";
    public const string ResetPassword = "password_reset";

    public Guid Id { get; init; }

    public Guid UserId { get; init; }

    public string Purpose { get; init; } = "";

    public byte[] TokenHash { get; init; } = [];

    public DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? UsedAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public DbSet<UserRow> Users => Set<UserRow>();

    public DbSet<VerificationTokenRow> VerificationTokens => Set<VerificationTokenRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserRow>(user =>
        {
            user.ToTable("users", "identity");
            user.Property(row => row.Id).HasColumnName("id");
            user.Property(row => row.Status).HasColumnName("status").HasConversion(new ValueConverter<UserStatus, string>(
                status => ToColumn(status), text => FromColumn(text)));
            user.Property(row => row.WorkspaceId).HasColumnName("workspace_id");
            user.Property(row => row.Email).HasColumnName("email").HasColumnType("citext");
            user.Property(row => row.EmailVerifiedAt).HasColumnName("email_verified_at");
            user.Property(row => row.Username).HasColumnName("username").HasColumnType("citext");
            user.Property(row => row.DisplayName).HasColumnName("display_name");
            user.Property(row => row.Locale).HasColumnName("locale");
            user.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        });
        modelBuilder.Entity<VerificationTokenRow>(token =>
        {
            token.ToTable("verification_tokens", "identity");
            token.Property(row => row.Id).HasColumnName("id");
            token.Property(row => row.UserId).HasColumnName("user_id");
            token.Property(row => row.Purpose).HasColumnName("purpose");
            token.Property(row => row.TokenHash).HasColumnName("token_hash");
            token.Property(row => row.ExpiresAt).HasColumnName("expires_at");
            token.Property(row => row.UsedAt).HasColumnName("used_at");
            token.Property(row => row.CreatedAt).HasColumnName("created_at");
        });
    }

    private static string ToColumn(UserStatus status) => status switch
    {
        UserStatus.Unverified => "unverified",
        UserStatus.Active => "active",
        UserStatus.Locked => "locked",
        UserStatus.PendingDeletion => "pending_deletion",
        UserStatus.Deleted => "deleted",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    internal static UserStatus FromColumn(string text) => text switch
    {
        "unverified" => UserStatus.Unverified,
        "active" => UserStatus.Active,
        "locked" => UserStatus.Locked,
        "pending_deletion" => UserStatus.PendingDeletion,
        "deleted" => UserStatus.Deleted,
        _ => throw new ArgumentOutOfRangeException(nameof(text)),
    };
}
