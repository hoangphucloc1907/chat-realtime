using System.Net.Http.Json;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using ChatCore.IntegrationTests;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;

[assembly: AssemblyFixture(typeof(ObjectStorageFixture))]

namespace ChatCore.IntegrationTests;

/// <summary>
/// Garage with the configuration, the keys and the permissions of Compose: its own init.sh sets it up. Started on first use.
/// </summary>
public sealed class ObjectStorageFixture : IAsyncDisposable
{
    // The images of compose.yaml (ADR-0024).
    private const string Garage =
        "dxflrs/garage:v2.6.0@sha256:4b5a318fc9fe2fbec5d3af590eeafe05d83492e6411266fa0b9e215c20264013";

    private const string Curl =
        "curlimages/curl:8.24.0@sha256:7e4453d5b75226300a567e6b7b865d8c0da503d1550bbf5cd57849d69c8d9d4c";

    private const int Port = 9000;
    private const int AdminPort = 3903;
    private const string AdminToken = "test-only";

    public static readonly (string AccessKey, string SecretKey) Api = ($"GK{new string('a', 24)}", new string('1', 64));
    public static readonly (string AccessKey, string SecretKey) Worker = ($"GK{new string('b', 24)}", new string('2', 64));

    /// <summary>For the tests alone: reads both buckets, to see what is really there.</summary>
    public static readonly (string AccessKey, string SecretKey) Reader = ($"GK{new string('c', 24)}", new string('4', 64));

    private readonly SemaphoreSlim _starting = new(1);
    private bool _isStarted;
    private INetwork? _network;
    private IContainer? _garage;

    public string Endpoint => $"http://{_garage!.Hostname}:{_garage.GetMappedPublicPort(Port)}";

    public async Task StartedAsync()
    {
        await _starting.WaitAsync();
        try
        {
            if (!_isStarted)
            {
                await StartAsync();
                _isStarted = true;
            }
        }
        finally
        {
            _starting.Release();
        }
    }

    public AmazonS3Client Connect((string AccessKey, string SecretKey) key) => new(
        new BasicAWSCredentials(key.AccessKey, key.SecretKey),
        new AmazonS3Config
        {
            ServiceURL = Endpoint,
            AuthenticationRegion = "garage",
            ForcePathStyle = true,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        });

    /// <summary>As at every start of Compose.</summary>
    public async Task RunInitAsync()
    {
        var init = new ContainerBuilder(Curl)
            .WithNetwork(_network)
            .WithEntrypoint("sh", "/init.sh")
            .WithEnvironment("ALLOWED_ORIGIN", "http://localhost")
            .WithResourceMapping(await ReadAsync("init.sh"), FilePath.Of("/init.sh"));
        init = new Dictionary<string, string>
        {
            ["objectstore_admin_token"] = AdminToken,
            ["objectstore_api_access_key"] = Api.AccessKey,
            ["objectstore_api_secret_key"] = Api.SecretKey,
            ["objectstore_worker_access_key"] = Worker.AccessKey,
            ["objectstore_worker_secret_key"] = Worker.SecretKey,
        }.Aggregate(init, (builder, secret) => builder.WithResourceMapping(
            System.Text.Encoding.UTF8.GetBytes(secret.Value), FilePath.Of($"/run/secrets/{secret.Key}")));
        await using var container = init.Build();
        await container.StartAsync();
        var exit = await container.GetExitCodeAsync();
        var (output, errors) = await container.GetLogsAsync();
        Assert.True(exit == 0, output + errors);
    }

    public async ValueTask DisposeAsync()
    {
        if (_garage is not null)
        {
            await _garage.DisposeAsync();
        }

        if (_network is not null)
        {
            await _network.DisposeAsync();
        }

        _starting.Dispose();
    }

    private async Task StartAsync()
    {
        _network = new NetworkBuilder().Build();
        await _network.CreateAsync();
        _garage = new ContainerBuilder(Garage)
            .WithNetwork(_network)
            .WithNetworkAliases("objectstore")
            .WithCommand("/garage", "server", "--single-node")
            .WithEnvironment("GARAGE_RPC_SECRET", new string('3', 64))
            .WithEnvironment("GARAGE_ADMIN_TOKEN", AdminToken)
            .WithResourceMapping(await ReadAsync("garage.toml"), FilePath.Of("/etc/garage.toml"))
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithPortBinding(AdminPort, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("/garage", "status"))
            .Build();
        await _garage.StartAsync();
        await RunInitAsync();
        await AddReaderAsync();
    }

    private async Task AddReaderAsync()
    {
        using var admin = new HttpClient { BaseAddress = new Uri($"http://{_garage!.Hostname}:{_garage.GetMappedPublicPort(AdminPort)}") };
        admin.DefaultRequestHeaders.Authorization = new("Bearer", AdminToken);
        await PostAsync("ImportKey", new { name = "reader", accessKeyId = Reader.AccessKey, secretAccessKey = Reader.SecretKey });
        foreach (var bucket in (string[])["uploads", "media"])
        {
            var id = (await admin.GetFromJsonAsync<JsonElement>($"/v2/GetBucketInfo?globalAlias={bucket}")).GetProperty("id").GetString();
            await PostAsync("AllowBucketKey", new
            {
                bucketId = id,
                accessKeyId = Reader.AccessKey,
                permissions = new { read = true, write = false, owner = false },
            });
        }

        async Task PostAsync(string operation, object body)
        {
            using var response = await admin.PostAsJsonAsync($"/v2/{operation}", body);
            response.EnsureSuccessStatusCode();
        }
    }

    /// <summary>With the line ends of the containers, whatever Git has made of them.</summary>
    private static async Task<byte[]> ReadAsync(string name) => System.Text.Encoding.UTF8.GetBytes(
        (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "objectstore", name))).ReplaceLineEndings("\n"));
}
