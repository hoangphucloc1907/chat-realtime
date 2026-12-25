namespace ChatCore.Platform.Configuration;

/// <summary>Port for reading secrets (extensibility §1, ADR-0021). Secrets never come from environment variables.</summary>
public interface ISecretSource
{
    /// <summary>Returns null when the secret does not exist or is empty.</summary>
    string? Find(string name);
}
