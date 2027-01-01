using System.Buffers.Binary;
using System.Diagnostics;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Domain;
using Microsoft.Extensions.Logging;

namespace ChatCore.Media.Infrastructure;

/// <summary>
/// Runs ChatCore.ImageProcessor, which lies beside this program, once for each picture. A file can make the decoder crash,
/// run for ever or use up the memory (TH-06, TH-27): that ends the other process, and the worker goes on with its messages.
/// </summary>
internal sealed partial class ChildProcessImageProcessor(
    ILogger<ChildProcessImageProcessor> logger, string program, TimeSpan timeLimit) : IImageProcessor
{
    // Exit codes of ChatCore.ImageProcessor.
    private const int Done = 0;
    private const int Usage = 2;
    private const int NoDecoder = 3;
    private const int TooManyPixels = 10;
    private const int Unreadable = 11;
    private const int HeaderBytes = 1 + 16; // The first byte says that it has begun with the file.

    // A crash can also come from outside, for example when the memory was used up by something else.
    private const int Attempts = 2;

    // Assumption: a GIF with 39 million pixels, the slowest kind, took 11 s on the development machine. Below the time that
    // an event may take (Events__HandlerTimeoutSeconds).
    private static readonly TimeSpan _timeLimit = TimeSpan.FromSeconds(24);

    // The only settings that the other process gets: none of this one, which may name secrets.
    private static readonly string[] _inherited = ["PATH", "DOTNET_ROOT", "SystemRoot", "TEMP", "TMP", "TMPDIR"];

    public ChildProcessImageProcessor(ILogger<ChildProcessImageProcessor> logger)
        : this(logger, "ChatCore.ImageProcessor.dll", _timeLimit)
    {
    }

    public async Task<ImageResult> ProcessAsync(
        ReadOnlyMemory<byte> file, string mime, ThumbnailSize thumbnail, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeLimit); // For all attempts together.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (exitCode, output, errors) = await RunAsync(file, mime, thumbnail, limit.Token);
                switch (exitCode)
                {
                    case Done when Read(output) is { } image:
                        return new ImageResult(image, null);
                    case TooManyPixels:
                        return new ImageResult(null, RejectReason.TooManyPixels);
                    case Unreadable:
                        return new ImageResult(null, RejectReason.Unreadable);
                    case Usage or NoDecoder:
                        // A mistake of ours. The event comes again, so no picture is lost because of it.
                        throw new InvalidOperationException($"The image processor cannot work: {errors}");
                    case var _ when output is not [1, ..]:
                        throw new InvalidOperationException($"The image processor does not start: exit code {exitCode}, {errors}");
                    default:
                        LogCrashed(logger, exitCode, attempt);
                        if (attempt == Attempts)
                        {
                            return new ImageResult(null, RejectReason.Unreadable);
                        }

                        break;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LogTooSlow(logger);
                return new ImageResult(null, RejectReason.TooSlow);
            }
        }
    }

    private async Task<(int ExitCode, byte[] Output, string Errors)> RunAsync(
        ReadOnlyMemory<byte> file, string mime, ThumbnailSize thumbnail, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(FindDotnet())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in (string[])
            [
                Path.Combine(AppContext.BaseDirectory, program),
                mime,
                $"{thumbnail.Side}",
                thumbnail.IsCover ? "cover" : "fit",
            ])
        {
            start.ArgumentList.Add(argument);
        }

        var inherited = _inherited.Select(name => (name, Environment.GetEnvironmentVariable(name))).ToArray();
        start.Environment.Clear();
        foreach (var (name, value) in inherited)
        {
            start.Environment[name] = value;
        }

        start.Environment["DOTNET_EnableDiagnostics"] = "0"; // The file system of the container cannot be written to.
        start.Environment["DOTNET_gcServer"] = "0";
        start.Environment["VIPS_CONCURRENCY"] = "2"; // The worker has other work.
        using var process = Process.Start(start)!;
        try
        {
            LowerPriority(process);
            var output = ReadAllAsync(process.StandardOutput.BaseStream, cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(file, cancellationToken);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It has ended before it has read everything; the exit code says why.
            }

            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        await stream.CopyToAsync(content, cancellationToken);
        return content.ToArray();
    }

    private static ProcessedImage? Read(byte[] output)
    {
        if (output.Length < HeaderBytes)
        {
            return null;
        }

        var numbers = Enumerable.Range(0, 4)
            .Select(index => BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(1 + (index * 4)))).ToArray();
        var (file, thumbnail) = (numbers[2], numbers[3]);
        return file > 0 && thumbnail > 0 && HeaderBytes + (long)file + thumbnail == output.Length
            ? new ProcessedImage(
                numbers[0], numbers[1], output.AsMemory(HeaderBytes, file), output.AsMemory(HeaderBytes + file, thumbnail))
            : null;
    }

    private static void LowerPriority(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It has ended already.
        }
    }

    /// <summary>The runtime of this process, or the one in the path when this is a program with a host of its own.</summary>
    private static string FindDotnet() =>
        Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path) == "dotnet" ? path : "dotnet";

    [LoggerMessage(LogLevel.Warning, "The image processor ended with exit code {ExitCode} in attempt {Attempt}")]
    private static partial void LogCrashed(ILogger logger, int exitCode, int attempt);

    [LoggerMessage(LogLevel.Warning, "The image processor did not finish in time and was stopped")]
    private static partial void LogTooSlow(ILogger logger);
}
