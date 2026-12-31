using System.Security.Cryptography;

namespace ChatCore.Media.Application;

/// <summary>Random, and without the name of the file (ADR-0012 §1).</summary>
internal static class ObjectKeys
{
    /// <summary>Where clients can write.</summary>
    public static string Incoming(Guid workspaceId) => $"incoming/{Checked(workspaceId)}";

    /// <summary>
    /// For a form that is asked for again after the check. Always the same key: such requests do not count towards the limit
    /// of uploads, so they must not be able to fill the storage.
    /// </summary>
    public static string AfterCheck(Guid workspaceId, Guid attachmentId) => $"incoming/{workspaceId}/{attachmentId:N}";

    /// <summary>For the copy that is checked and kept. No form ever names such a key.</summary>
    public static string Checked(Guid workspaceId) => $"{workspaceId}/{RandomNumberGenerator.GetHexString(32, lowercase: true)}";

    /// <summary>
    /// The processed copy. Follows from the attachment, so whoever processes it again writes the same object. Nobody has to
    /// guess it to read it: the bucket is private.
    /// </summary>
    public static string Processed(Guid workspaceId, Guid attachmentId) => $"{workspaceId}/{attachmentId:N}/image";

    public static string Thumbnail(Guid workspaceId, Guid attachmentId) => $"{workspaceId}/{attachmentId:N}/thumbnail";
}
