namespace ChatCore.Host.Tests;

/// <summary>
/// The address of the client goes into the audit log and decides IP rate limits, so only our own proxy may name it.
/// </summary>
public sealed class ClientAddressTests
{
    [Theory]
    // Peer, X-Forwarded-For, address seen by the application
    [InlineData("172.18.0.5", "203.0.113.7", "203.0.113.7")]
    [InlineData("172.18.0.5", null, "172.18.0.5")]
    // The client wrote the first entry itself; the proxy appended the address it saw.
    [InlineData("172.18.0.5", "1.1.1.1, 203.0.113.7", "203.0.113.7")]
    // Two proxies of ours: cloudflared reports the client, Traefik reports cloudflared.
    [InlineData("172.18.0.5", "203.0.113.7, 172.18.0.9", "203.0.113.7")]
    [InlineData("172.18.0.5", "10.0.0.1, 203.0.113.7, 172.18.0.9", "203.0.113.7")]
    // Not from our proxy: the header is worth nothing.
    [InlineData("198.51.100.9", "203.0.113.7", "198.51.100.9")]
    [InlineData("172.18.0.5", "nonsense", "172.18.0.5")]
    public async Task Address_is_taken_from_the_trusted_proxy_only(string peer, string? forwardedFor, string expected)
    {
        using var host = new TestHost("api", overrides: ("Proxy:TrustedNetworks", "172.16.0.0/12, 10.0.0.0/8"));

        Assert.Equal(expected, await ReadAddressAsync(host, peer, forwardedFor));
    }

    [Fact]
    public async Task Header_is_ignored_when_no_proxy_is_configured()
    {
        using var host = new TestHost("api");

        Assert.Equal("172.18.0.5", await ReadAddressAsync(host, "172.18.0.5", "203.0.113.7"));
    }

    [Fact]
    public void Malformed_network_stops_startup_and_is_named()
    {
        using var host = new TestHost("api", overrides: ("Proxy:TrustedNetworks", "172.16.0.0/12, everyone"));

        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient());

        Assert.Contains("Proxy__TrustedNetworks", error.Message, StringComparison.Ordinal);
    }

    private static async Task<string> ReadAddressAsync(TestHost host, string peer, string? forwardedFor)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/test/address");
        request.Headers.Add(TestHost.PeerHeader, peer);
        if (forwardedFor is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }
}
