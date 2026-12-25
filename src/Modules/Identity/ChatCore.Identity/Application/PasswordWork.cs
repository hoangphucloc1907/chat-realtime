using System.Security.Cryptography;
using ChatCore.Identity.Application.Ports;

namespace ChatCore.Identity.Application;

/// <summary>
/// The only way to hash or check a password. Each takes 19 MiB and a processor for some time, so a process does only a few
/// at once; the others wait, and when that takes too long the request is refused instead of piling up.
/// </summary>
internal sealed class PasswordWork(IPasswordHasher hasher, PasswordWorkOptions options) : IDisposable
{
    /// <summary>Assumption; to be checked with the duration of POST /v1/auth/login in the load test.</summary>
    private static readonly TimeSpan _maxWait = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _slots = new(
        options.MaxConcurrentPasswordHashes > 0 ? options.MaxConcurrentPasswordHashes : Environment.ProcessorCount);

    /// <summary>
    /// Checked when there is no hash to compare with, so that this takes as long as a wrong password (TH-11). Made by the
    /// same hasher, because the time depends on its parameters. Nobody knows the password.
    /// </summary>
    private readonly string _substitute = hasher.Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    /// <summary>Null when the process is too busy.</summary>
    public async Task<string?> HashAsync(string password, CancellationToken cancellationToken) =>
        await RunAsync(() => hasher.Hash(password), cancellationToken) is (true, var hash) ? hash : null;

    /// <summary>
    /// Whether the password matches; without a hash the same work is done for nothing. Null when the process is too busy.
    /// </summary>
    public async Task<bool?> VerifyAsync(string password, string? hash, CancellationToken cancellationToken) =>
        await RunAsync(() => hasher.Verify(password, hash ?? _substitute), cancellationToken) is (true, var matches)
            ? matches && hash is not null
            : null;

    public void Dispose() => _slots.Dispose();

    private async Task<(bool IsDone, T? Result)> RunAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        if (!await _slots.WaitAsync(_maxWait, cancellationToken))
        {
            return default;
        }

        try
        {
            return (true, work());
        }
        finally
        {
            _slots.Release();
        }
    }
}
