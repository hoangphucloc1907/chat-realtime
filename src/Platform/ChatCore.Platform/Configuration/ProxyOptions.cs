using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Platform.Configuration;

/// <summary>The networks from which our own reverse proxy connects.</summary>
internal static class ProxyOptions
{
    private const string Key = "Proxy:TrustedNetworks";

    /// <summary>
    /// Comma-separated CIDR ranges. Empty: nobody may say in X-Forwarded-For who the client is, and the address of the
    /// connection counts.
    /// </summary>
    public static IReadOnlyList<IPNetwork> ReadTrustedNetworks(IConfiguration configuration)
    {
        var networks = new List<IPNetwork>();
        foreach (var text in (configuration[Key] ?? "").Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            networks.Add(IPNetwork.TryParse(text, out var network)
                ? network
                : throw new OptionsValidationException(
                    Key, typeof(ProxyOptions), [$"Proxy__TrustedNetworks: '{text}' is not a network such as 172.16.0.0/12."]));
        }

        return networks;
    }
}
