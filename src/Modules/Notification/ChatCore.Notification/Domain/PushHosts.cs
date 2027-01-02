namespace ChatCore.Notification.Domain;

/// <summary>
/// The push services the server may call (INV-40, TH-17, RV-017). A client names the address, so without this list it could
/// make the worker send requests anywhere.
/// </summary>
internal sealed class PushHosts
{
    /// <summary>As in openapi.yaml.</summary>
    public const int MaxEndpointLength = 2048;

    private readonly HashSet<string> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _suffixes = [];

    private PushHosts()
    {
    }

    /// <summary>
    /// Names separated by commas. <c>*.example.com</c> stands for every name below example.com, not for example.com itself.
    /// Null when an entry is no such name: a list that is broader than somebody believes must not start.
    /// </summary>
    public static PushHosts? Parse(string list)
    {
        var hosts = new PushHosts();
        foreach (var entry in list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var isSuffix = entry.StartsWith("*.", StringComparison.Ordinal);
            var name = isSuffix ? entry[2..] : entry;
            if (Uri.CheckHostName(name) is not UriHostNameType.Dns || !name.Contains('.', StringComparison.Ordinal) || name.EndsWith('.'))
            {
                return null;
            }

            if (isSuffix)
            {
                hosts._suffixes.Add("." + name);
            }
            else
            {
                hosts._exact.Add(name);
            }
        }

        return hosts._exact.Count + hosts._suffixes.Count == 0 ? null : hosts;
    }

    /// <summary>
    /// Whether the server may send to this address: https, one of the hosts as a whole name, and nothing else before the
    /// path, so no port, no user name and no other spelling that a second parser could read in another way.
    /// </summary>
    public bool Allow(string endpoint) => FindService(endpoint) is not null;

    /// <summary>
    /// The entry of the list that allows the address, null when none does. All addresses of one push service have the same,
    /// however many hosts it has.
    /// </summary>
    public string? FindService(string endpoint) => Read(endpoint) is not { } host
        ? null
        : _exact.TryGetValue(host, out var exact)
            ? exact
            : _suffixes.Find(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) is { } found
                ? "*" + found
                : null;

    private static string? Read(string endpoint) =>
        endpoint.Length <= MaxEndpointLength
        && Uri.TryCreate(endpoint, UriKind.Absolute, out var url)
        && url.HostNameType is UriHostNameType.Dns
        && endpoint.StartsWith($"https://{url.Host}/", StringComparison.OrdinalIgnoreCase)
        && url.Fragment.Length == 0
        && !endpoint.Any(character => character is <= ' ' or '\\' or > '~')
            ? url.Host
            : null;
}
