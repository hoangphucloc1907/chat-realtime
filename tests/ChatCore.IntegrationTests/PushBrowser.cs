using System.Buffers.Text;
using System.Security.Cryptography;

namespace ChatCore.IntegrationTests;

/// <summary>What a browser that receives notifications has: an address at a push service, and the keys to it.</summary>
public sealed class PushBrowser(string host = "fcm.googleapis.com") : IDisposable
{
    public ECDiffieHellman Key { get; } = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public byte[] Secret { get; } = RandomNumberGenerator.GetBytes(16);

    public string Endpoint { get; } = $"https://{host}/send/{Cluster.NewId():N}";

    public string PublicKey => VapidKeys.Encode(Key);

    public object Subscription => With();

    /// <summary>The same with one thing changed.</summary>
    public object With(string? endpoint = null, string? p256dh = null, string? auth = null) => new
    {
        endpoint = endpoint ?? Endpoint,
        keys = new { p256dh = p256dh ?? PublicKey, auth = auth ?? Base64Url.EncodeToString(Secret) },
    };

    public void Dispose() => Key.Dispose();
}
