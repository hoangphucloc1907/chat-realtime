using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ChatCore.Host.Tests;

/// <summary>Health endpoints per role. The dependencies of the test host are unreachable on purpose.</summary>
public sealed class HealthTests
{
    [Theory]
    [InlineData("api")]
    [InlineData("gateway")]
    [InlineData("worker")]
    public async Task Live_does_not_depend_on_other_services(string role)
    {
        using var host = new TestHost(role);
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("api", "postgresql", "Unhealthy")]
    [InlineData("worker", "postgresql", "Unhealthy")]
    [InlineData("gateway", "valkey", "Unhealthy")]
    public async Task Not_ready_without_the_dependency_the_role_needs(string role, string check, string status)
    {
        using var host = new TestHost(role);
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(status, (await ReadChecksAsync(response)).GetProperty(check).GetString());
    }

    [Fact]
    public async Task Api_reports_lost_Valkey_as_degraded_only_because_REST_keeps_working()
    {
        using var host = new TestHost("api"); // FM-13, NFR-015
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal("Degraded", (await ReadChecksAsync(response)).GetProperty("valkey").GetString());
    }

    [Fact]
    public async Task Gateway_has_no_database_check()
    {
        using var host = new TestHost("gateway"); // ADR-0004
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.False((await ReadChecksAsync(response)).TryGetProperty("postgresql", out _));
    }

    [Theory]
    [InlineData("api", "Database:ConnectionString", "Host=127.0.0.1;Port={0};Username=app_rw;Database=chatcore")]
    [InlineData("gateway", "Redis:Configuration", "127.0.0.1:{0}")]
    public async Task Answers_quickly_when_the_dependency_hangs(string role, string key, string setting)
    {
        // Accepts connections and never answers, like a paused server or a network that drops packets.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;
        using var host = new TestHost(
            role, overrides: (key, string.Format(CultureInfo.InvariantCulture, setting, port)));
        using var client = host.CreateClient();
        var watch = Stopwatch.StartNew();

        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(8));
    }

    private static async Task<JsonElement> ReadChecksAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return JsonDocument.Parse(body).RootElement.GetProperty("checks");
    }
}
