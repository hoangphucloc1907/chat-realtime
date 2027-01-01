using NetVips;

namespace ChatCore.ImageProcessor;

/// <summary>What the worker reads from the exit code. Anything else means that the process has crashed.</summary>
internal static class ExitCodes
{
    public const int Done = 0;
    public const int Usage = 2;

    /// <summary>libvips is missing or does not load: that says nothing about the file.</summary>
    public const int NoDecoder = 3;
    public const int TooManyPixels = 10;
    public const int Unreadable = 11;
}

internal sealed class TooManyPixelsException : Exception;

/// <param name="Width">Of one frame, after the orientation was applied.</param>
/// <param name="Height">The same.</param>
/// <param name="File">A new file of the same type, without anything that says something about its origin.</param>
/// <param name="Thumbnail">One still frame as WebP.</param>
internal sealed record Picture(int Width, int Height, byte[] File, byte[] Thumbnail)
{
    // ADR-0012 §4, assumption. Of all frames together: a file of a few KB can have thousands of large ones.
    private const long MaxPixels = 50_000_000;

    // Only these four of the many formats that libvips knows can be read at all (TH-06, TH-27).
    private static readonly string[] _loaders =
        ["VipsForeignLoadJpeg", "VipsForeignLoadPng", "VipsForeignLoadWebp", "VipsForeignLoadNsgif"];

    public static Picture Process(byte[] file, string mime, int thumbnailSide, bool isCover)
    {
        Operation.Block("VipsForeignLoad", true);
        foreach (var loader in _loaders)
        {
            Operation.Block(loader, false);
        }

        // Reads only the head: nothing is decoded before the size is known.
        using var source = Load(file, mime);
        var frames = source.Contains("n-pages") ? (int)source.Get("n-pages") : 1;
        var frameHeight = source.PageHeight;
        if ((long)source.Width * frameHeight * frames > MaxPixels)
        {
            throw new TooManyPixelsException();
        }

        using var colored = ToStandardColors(source);
        if (frames > 1)
        {
            using var first = colored.Crop(0, 0, colored.Width, frameHeight).CopyMemory();
            var thumbnail = Shrink(first, thumbnailSide, isCover);
            // Again from the beginning, because frames are read one after the other.
            using var all = Load(file, mime);
            using var allColored = ToStandardColors(all);
            return new Picture(colored.Width, frameHeight, Save(allColored, mime), thumbnail);
        }

        using var decoded = colored.CopyMemory(); // Turning needs the rows in another order than they come.
        using var upright = decoded.Autorot();
        return new Picture(
            upright.Width, upright.Height, Save(upright, mime), Shrink(upright, thumbnailSide, isCover));
    }

    /// <summary>A file that is cut off or damaged is an error, not a picture with a grey half.</summary>
    private static Image Load(byte[] file, string mime) => mime switch
    {
        "image/jpeg" => Image.JpegloadBuffer(file, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error),
        "image/png" => Image.PngloadBuffer(file, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error),
        "image/webp" => Image.WebploadBuffer(file, n: -1, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error),
        "image/gif" => Image.GifloadBuffer(file, n: -1, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error),
        _ => throw new VipsException($"No picture: {mime}"),
    };

    /// <summary>
    /// sRGB with 8 bits, which every screen shows the same way without a colour profile. So the profile, which can say where
    /// a picture comes from, can go without changing the colours.
    /// </summary>
    private static Image ToStandardColors(Image image)
    {
        if (image.Contains("icc-profile-data") || image.Interpretation == Enums.Interpretation.Cmyk)
        {
            try
            {
                // Used for CMYK without a profile of its own; libvips brings one for print.
                using var converted = image.Interpretation == Enums.Interpretation.Cmyk
                    ? image.IccTransform("srgb", embedded: true, inputProfile: "cmyk", depth: 8)
                    : image.IccTransform("srgb", embedded: true, depth: 8);
                return converted.Copy();
            }
            catch (VipsException)
            {
                // A profile that does not fit the picture. Without it the values are taken as they are.
            }
        }

        return image.Interpretation is Enums.Interpretation.Bw or Enums.Interpretation.Grey16
            ? image.Colourspace(Enums.Interpretation.Bw)
            : image.Colourspace(Enums.Interpretation.Srgb);
    }

    private static byte[] Save(Image image, string mime) => mime switch
    {
        "image/jpeg" => image.JpegsaveBuffer(q: 88, optimizeCoding: true, keep: Enums.ForeignKeep.None),
        // One with a list of colours would become several times as large without it. Without dithering up to 256 colours stay
        // exactly as they are.
        "image/png" => image.PngsaveBuffer(palette: image.Contains("palette"), dither: 0, keep: Enums.ForeignKeep.None),
        "image/webp" => image.WebpsaveBuffer(q: 88, effort: 3, keep: Enums.ForeignKeep.None),
        // With the colours of the file: choosing new ones for every frame takes longer and gains nothing.
        _ => image.GifsaveBuffer(effort: 1, reuse: true, keep: Enums.ForeignKeep.None),
    };

    private static byte[] Shrink(Image image, int side, bool isCover)
    {
        using var small = isCover
            ? image.ThumbnailImage(side, height: side, size: Enums.Size.Down, crop: Enums.Interesting.Centre)
            : image.ThumbnailImage(side, height: side, size: Enums.Size.Down);
        return small.WebpsaveBuffer(q: 80, keep: Enums.ForeignKeep.None);
    }
}
