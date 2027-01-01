using System.Buffers.Binary;
using ChatCore.ImageProcessor;

// ChatCore.ImageProcessor <type of the file> <longest side of the thumbnail> <fit|cover>
// The file comes from the standard input. The answer goes to the standard output: one byte when this program works and begins
// with the file, so that whoever started it can tell a mistake in the installation from a file that made it crash; then width, height, length of the picture and
// length of the thumbnail (four times 32 bits, little-endian), then both files. The exit code says why there is none.
if (args is not [var mime, var side, var fit] || !int.TryParse(side, out var thumbnailSide))
{
    Console.Error.WriteLine("Usage: ChatCore.ImageProcessor <type> <side> <fit|cover>");
    return ExitCodes.Usage;
}

SacrificeBeforeTheWorker();
if (!NetVips.ModuleInitializer.VipsInitialized)
{
    Console.Error.WriteLine(NetVips.ModuleInitializer.Exception?.Message ?? "libvips does not start.");
    return ExitCodes.NoDecoder;
}

await using var input = Console.OpenStandardInput();
using var file = new MemoryStream();
await input.CopyToAsync(file);
await using var output = Console.OpenStandardOutput();
output.WriteByte(1);
await output.FlushAsync();
try
{
    var picture = Picture.Process(file.ToArray(), mime, thumbnailSide, isCover: fit == "cover");
    var header = new byte[16];
    BinaryPrimitives.WriteInt32LittleEndian(header, picture.Width);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), picture.Height);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), picture.File.Length);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), picture.Thumbnail.Length);
    await output.WriteAsync(header);
    await output.WriteAsync(picture.File);
    await output.WriteAsync(picture.Thumbnail);
    return ExitCodes.Done;
}
catch (TooManyPixelsException)
{
    return ExitCodes.TooManyPixels;
}
catch (NetVips.VipsException exception)
{
    // Says what is wrong with the file, never what is in it.
    Console.Error.WriteLine(exception.Message);
    return ExitCodes.Unreadable;
}

// When the container runs out of memory, the system ends this process and not the worker.
static void SacrificeBeforeTheWorker()
{
    if (OperatingSystem.IsLinux())
    {
        File.WriteAllText("/proc/self/oom_score_adj", "1000");
    }
}
