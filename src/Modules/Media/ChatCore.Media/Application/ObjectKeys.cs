using System.Security.Cryptography;

namespace ChatCore.Media.Application;

/// <summary>Random, and without the name of the file (ADR-0012 §1).</summary>
internal static class ObjectKeys
{
    /// <summary>Where clients can write.</summary>
    public static string Incoming(Guid workspaceId) => $"incoming/{Checked(workspaceId)}";

    /// <summary>For the copy that is checked and kept. No form ever names such a key.</summary>
    public static string Checked(Guid workspaceId) => $"{workspaceId}/{RandomNumberGenerator.GetHexString(32, lowercase: true)}";
}
