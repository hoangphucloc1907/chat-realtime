namespace ChatCore.Notification.Domain;

/// <summary>
/// With this key a browser subscribes, and accepts only pushes signed with the private one (RFC 8292), which only the worker
/// has (ADR-0021).
/// </summary>
internal sealed record VapidPublicKey(string Value)
{
    /// <summary>Null when browsers could not use it.</summary>
    public static VapidPublicKey? Parse(string? text) =>
        text is not null && P256.IsPublicKey(text) ? new VapidPublicKey(text) : null;
}
