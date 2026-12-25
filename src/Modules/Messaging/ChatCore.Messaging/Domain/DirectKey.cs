namespace ChatCore.Messaging.Domain;

/// <summary>
/// The same for both people of a 1-1 conversation, whoever opens it: "{smaller uuid}:{larger uuid}" (INV-14). Stored, so the
/// form must never change.
/// </summary>
internal static class DirectKey
{
    public static string For(Guid one, Guid other)
    {
        var (first, second) = (one.ToString(), other.ToString());
        return string.CompareOrdinal(first, second) < 0 ? $"{first}:{second}" : $"{second}:{first}";
    }
}
