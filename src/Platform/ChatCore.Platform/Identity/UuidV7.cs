namespace ChatCore.Platform.Identity;

public static class UuidV7
{
    /// <summary>A new entity ID (ADR-0007). The clock is a parameter so that tests control it (CG-24).</summary>
    public static Guid Create(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return Guid.CreateVersion7(time.GetUtcNow());
    }
}
