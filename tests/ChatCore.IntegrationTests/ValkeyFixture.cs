using ChatCore.IntegrationTests;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using StackExchange.Redis;

[assembly: AssemblyFixture(typeof(ValkeyFixture))]

namespace ChatCore.IntegrationTests;

/// <summary>One Valkey server for the whole run; keys contain random IDs, so test classes do not meet.</summary>
public sealed class ValkeyFixture : IAsyncLifetime
{
    // The image of compose.yaml (ADR-0024).
    private const string Image =
        "valkey/valkey:9.1.5-trixie@sha256:9ab374a75bc29ec827307db7fb922365ce1e0af211366a886cbf4cc1aa74d93b";

    public const string Password = "test-only";
    private const int Port = 6379;

    private readonly IContainer _container = new ContainerBuilder(Image)
        .WithCommand("valkey-server", "--requirepass", Password, "--appendonly", "yes")
        .WithPortBinding(Port, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("valkey-cli", "-a", Password, "ping"))
        .Build();

    public string Address => $"{_container.Hostname}:{_container.GetMappedPublicPort(Port)}";

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    public Task<ConnectionMultiplexer> ConnectAsync() =>
        ConnectionMultiplexer.ConnectAsync($"{Address},password={Password},allowAdmin=true");
}
