using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ChatCore.IntegrationTests;
using Docker.DotNet;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using StackExchange.Redis;

[assembly: AssemblyFixture(typeof(ValkeyFixture))]

namespace ChatCore.IntegrationTests;

/// <summary>One Valkey server for the whole run; keys contain random IDs, so test classes do not meet.</summary>
public sealed class ValkeyFixture : ValkeyServer;

/// <summary>A Valkey server of its own, for tests that stop it, read its statistics or use the shared event streams.</summary>
public class ValkeyServer : IAsyncLifetime
{
    // The image of compose.yaml (ADR-0024).
    private const string Image =
        "valkey/valkey:9.1.5-trixie@sha256:9ab374a75bc29ec827307db7fb922365ce1e0af211366a886cbf4cc1aa74d93b";

    public const string Password = "test-only";
    private const int Port = 6379;

    // Fixed, because Docker would choose another random port when the container starts again.
    private int _hostPort = FindFreePort();
    private readonly bool _appendOnly;
    private IContainer _container;

    public ValkeyServer()
        : this(appendOnly: true)
    {
    }

    public ValkeyServer(bool appendOnly)
    {
        _appendOnly = appendOnly;
        _container = Build();
    }

    public string Address => $"{_container.Hostname}:{_hostPort}";

    public async ValueTask InitializeAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _container.StartAsync();
                return;
            }
            catch (DockerApiException exception) when (attempt < 5 && IsPortTaken(exception))
            {
                // Another process has taken the port since it was found free.
                await _container.DisposeAsync();
                _hostPort = FindFreePort();
                _container = Build();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>kill -9: the server gets no chance to write its buffers.</summary>
    public async Task KillAsync()
    {
        using var kill = Process.Start("docker", ["kill", "--signal", "KILL", _container.Id]);
        await kill.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, kill.ExitCode);
    }

    /// <summary>As with a restart of the service: the server writes its buffers first.</summary>
    public async Task StopAsync()
    {
        using var stop = Process.Start("docker", ["stop", _container.Id]);
        await stop.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, stop.ExitCode);
    }

    public Task StartAgainAsync() => StartOnSamePortAsync();

    /// <summary>A new server at the same address, as after the loss of the volume.</summary>
    public async Task StartEmptyAsync()
    {
        await _container.DisposeAsync();
        _container = Build();
        await StartOnSamePortAsync();
    }

    /// <summary>
    /// The clients know the address, so the port cannot change, but something else may have taken it in the meantime. Then
    /// a new container with the data of this one tries again: Docker starts a container that has failed this way only
    /// without its port. Any other error of Docker ends the test.
    /// </summary>
    private async Task StartOnSamePortAsync()
    {
        var replaced = new List<IContainer>();
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await _container.StartAsync(TestContext.Current.CancellationToken);
                    return;
                }
                catch (DockerApiException exception) when (attempt < 20 && IsPortTaken(exception))
                {
                    replaced.Add(_container);
                    _container = Build(dataOf: _container);
                    await Task.Delay(500, TestContext.Current.CancellationToken);
                }
            }
        }
        finally
        {
            foreach (var container in replaced)
            {
                await container.DisposeAsync();
            }
        }
    }

    // Docker answers 500 for this as for much else, so only the text tells them apart.
    private static bool IsPortTaken(DockerApiException exception) =>
        exception.Message.Contains("address already in use", StringComparison.Ordinal)
        || exception.Message.Contains("port is already allocated", StringComparison.Ordinal)
        // Docker Desktop on Windows, when a program outside Docker has the port, also for an outgoing connection.
        || exception.Message.Contains("ports are not available", StringComparison.Ordinal);

    private IContainer Build(IContainer? dataOf = null) =>
        new ContainerBuilder(Image)
            .WithCommand("valkey-server", "--requirepass", Password, "--appendonly", _appendOnly ? "yes" : "no")
            .WithPortBinding(_hostPort, Port)
            .WithCreateParameterModifier(parameters =>
            {
                // The image keeps its data inside the container; a volume can be passed on.
                parameters.Volumes = new Dictionary<string, EmptyStruct> { ["/data"] = default };
                parameters.HostConfig!.VolumesFrom = dataOf is null ? [] : [dataOf.Id];
            })
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("valkey-cli", "-a", Password, "ping"))
            .Build();

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public Task<ConnectionMultiplexer> ConnectAsync() =>
        ConnectionMultiplexer.ConnectAsync($"{Address},password={Password},allowAdmin=true");
}
