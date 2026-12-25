namespace ChatCore.Identity.Domain;

/// <summary>BR-026.</summary>
internal static class SessionLimits
{
    public const int PerUser = 20;
    public static readonly TimeSpan Idle = TimeSpan.FromDays(30);
    public static readonly TimeSpan Absolute = TimeSpan.FromDays(90);
}
