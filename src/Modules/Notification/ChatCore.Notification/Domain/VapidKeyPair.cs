namespace ChatCore.Notification.Domain;

/// <summary>What the worker signs pushes with (RFC 8292). The private key is its secret alone (ADR-0021).</summary>
internal sealed record VapidKeyPair(string PublicKey, string PrivateKey)
{
    /// <summary>Null when browsers that subscribed with this public key would refuse what the private one signs.</summary>
    public static VapidKeyPair? Parse(string? publicKey, string? privateKey) =>
        publicKey is not null && privateKey is not null && P256.IsPair(publicKey, privateKey)
            ? new VapidKeyPair(publicKey, privateKey)
            : null;

    public override string ToString() => nameof(VapidKeyPair);
}
