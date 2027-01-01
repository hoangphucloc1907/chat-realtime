namespace ChatCore.Media.Domain;

/// <summary>How long a file that belongs to nothing stays (ADR-0012 §7).</summary>
internal static class UnattachedFiles
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>Shorter by far more than any request takes, so nothing can be sent while it is deleted.</summary>
    public static readonly TimeSpan Usable = TimeSpan.FromHours(23);

    /// <summary>An object in the storage that no record names. Forms for uploads are gone long before.</summary>
    public static readonly TimeSpan OrphanLifetime = TimeSpan.FromHours(48);
}
