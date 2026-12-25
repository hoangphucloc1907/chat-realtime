namespace ChatCore.Identity.Domain;

internal static class DefaultWorkspace
{
    /// <summary>The only workspace until workspaces can be created (migrations/0004_identity.sql).</summary>
    public static readonly Guid Id = Guid.Parse("00000000-0000-7000-8000-000000000001");
}
