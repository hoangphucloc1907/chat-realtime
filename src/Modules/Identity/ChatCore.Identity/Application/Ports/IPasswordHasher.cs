namespace ChatCore.Identity.Application.Ports;

/// <summary>Port PasswordHasher (ADR-0013 §1). Slow on purpose: apply the rate limit first.</summary>
internal interface IPasswordHasher
{
    /// <summary>The hash with its algorithm, parameters and salt, as text (PHC format).</summary>
    string Hash(string password);

    /// <summary>With the parameters named in the hash, so older hashes stay valid when the parameters change.</summary>
    bool Verify(string password, string hash);
}
