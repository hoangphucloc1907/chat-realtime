using ChatCore.Media.Application.Ports;
using ChatCore.Media.Domain;

namespace ChatCore.Media.Infrastructure;

/// <summary>Until files are really scanned (OQ-015).</summary>
internal sealed class NoopScanner : IMalwareScanner
{
    public Task<string> ScanAsync(string uploadKey, CancellationToken cancellationToken) =>
        Task.FromResult(ScanStatus.NotScanned);
}
