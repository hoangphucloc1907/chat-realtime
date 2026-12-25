namespace ChatCore.Identity.Contracts;

/// <summary>
/// What everybody may see of a person: UserPublic in common.schema.json. Of a deleted account only the ID is left, with
/// the name "Deleted user" (ADR-0022).
/// </summary>
public sealed record UserPublic(
    Guid Id, string Kind, string? Username, string DisplayName, Guid? AvatarAttachmentId, bool Deleted)
{
    /// <summary>The text of the contract; clients translate it with <see cref="Deleted"/>.</summary>
    public static UserPublic DeletedUser(Guid id, string kind = "user") =>
        new(id, kind, Username: null, DisplayName: "Deleted user", AvatarAttachmentId: null, Deleted: true);
}

/// <param name="User">
/// What others see. It does not tell that an account is suspended or being deleted: both can be undone, and they concern
/// only the person.
/// </param>
/// <param name="IsActive">Whether the person can be found and be brought into a conversation (BR-003, BR-024).</param>
public sealed record DirectoryEntry(UserPublic User, bool IsActive);

/// <summary>The only way for other modules to learn something about people (ADR-0002).</summary>
public interface IUserDirectory
{
    /// <summary>
    /// The people of the workspace among <paramref name="userIds"/>, with one query for all of them. Whoever is missing in
    /// the result does not exist, or has not completed the registration, which is the same for others (BR-003). The state
    /// can change right after the answer. Do not call it while holding a lock or a transaction.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, DirectoryEntry>> FindAsync(
        Guid workspaceId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
