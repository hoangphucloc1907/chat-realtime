namespace ChatCore.Platform.Configuration;

/// <summary>One file per secret, mounted read-only into the container (ADR-0021).</summary>
internal sealed class FileSecretSource(string folder) : ISecretSource
{
    public const string PathKey = "Secrets:Path";
    public const string DefaultPath = "/run/secrets";

    public string? Find(string name)
    {
        var file = Path.Combine(folder, name);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            // Editors and shells add a newline at the end of a file.
            var value = File.ReadAllText(file).TrimEnd('\r', '\n');
            return value.Length == 0 ? null : value;
        }
        catch (UnauthorizedAccessException)
        {
            // Mounted with the owner and mode of the host; the validators name the secret in their error.
            return null;
        }
    }
}
