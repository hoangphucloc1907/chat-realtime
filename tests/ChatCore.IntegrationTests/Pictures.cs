using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using NetVips;

namespace ChatCore.IntegrationTests;

/// <summary>Real picture files for the tests, as cameras and programs write them, and some that nobody should write.</summary>
internal static class Pictures
{
    private static readonly double[] _red = [230, 30, 30];
    private static readonly double[] _green = [30, 180, 30];
    private static readonly double[] _blue = [30, 30, 230];
    private static readonly double[] _white = [250, 250, 250];

    /// <summary>The corners of the scene: upper left, upper right, lower left, lower right.</summary>
    public static readonly double[][] Corners = [_red, _green, _blue, _white];

    /// <summary>Four fields of different colours, so that one can see how it is turned.</summary>
    public static Image Scene(int width = 60, int height = 40)
    {
        using var up = Field(_red, width / 2, height / 2).Join(Field(_green, width / 2, height / 2), Enums.Direction.Horizontal);
        using var down = Field(_blue, width / 2, height / 2).Join(Field(_white, width / 2, height / 2), Enums.Direction.Horizontal);
        return up.Join(down, Enums.Direction.Vertical).Copy(interpretation: Enums.Interpretation.Srgb);
    }

    /// <summary>The colours in the middle of the four fields, without what is transparent.</summary>
    public static double[][] CornersOf(Image image)
    {
        using var colors = image.Colourspace(Enums.Interpretation.Srgb);
        var (x, y) = (colors.Width / 4, colors.PageHeight / 4);
        return [At(x, y), At(3 * x, y), At(x, 3 * y), At(3 * x, 3 * y)];

        double[] At(int left, int top) => colors.Getpoint(left, top)[..3];
    }

    /// <summary>The scene as a camera stores it that was held in this way (EXIF orientation 1 to 8).</summary>
    public static byte[] Turned(int orientation, string format = ".jpg")
    {
        using var upright = Scene();
        using var stored = orientation switch
        {
            2 => upright.Flip(Enums.Direction.Horizontal),
            3 => upright.Rot180(),
            4 => upright.Flip(Enums.Direction.Vertical),
            5 => upright.Rot90().Flip(Enums.Direction.Horizontal),
            6 => upright.Rot270(),
            7 => upright.Rot270().Flip(Enums.Direction.Horizontal),
            8 => upright.Rot90(),
            _ => upright.Copy(),
        };
        using var marked = stored.Mutate(image => image.Set(GValue.GIntType, "orientation", orientation));
        return format == ".jpg" ? marked.JpegsaveBuffer(q: 95) : marked.WriteToBuffer(format);
    }

    /// <summary>A photo with everything that says who took it, where and with what: EXIF, XMP, IPTC, comment and preview.</summary>
    public static byte[] WithMetadata(string format = ".jpg")
    {
        using var scene = Scene();
        using var marked = scene.Mutate(image =>
        {
            image.Set(GValue.GStrType, "exif-ifd0-Make", "SecretCamera (SecretCamera, ASCII, 13 components, 13 bytes)");
            image.Set(GValue.GStrType, "exif-ifd3-GPSLatitude", "21/1 1/1 42/1 (21, 1, 42, Rational, 3 components, 24 bytes)");
            image.Set(GValue.GStrType, "exif-ifd3-GPSLongitude", "105/1 51/1 15/1 (105, 51, 15, Rational, 3 components, 24 bytes)");
            image.Set(GValue.BlobType, "xmp-data", "<x:xmpmeta>SecretXmp</x:xmpmeta>"u8.ToArray());
            image.Set(GValue.BlobType, "iptc-data", "Photoshop 3.0\0SecretIptc"u8.ToArray());
        });
        var file = format == ".jpg" ? marked.JpegsaveBuffer(q: 95) : marked.WriteToBuffer(format);
        if (format != ".jpg")
        {
            return file;
        }

        // A comment and a preview in a segment of its own, right after the start of the file.
        byte[] comment = [0xFF, 0xFE, 0, 15, .. "SecretComment"u8];
        byte[] preview = [.. "JFXX\0"u8, 0x10, .. "SecretPreview"u8, .. new byte[40_000]];
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(preview.Length + 2));
        return [0xFF, 0xD8, .. comment, 0xFF, 0xE0, .. length, .. preview, .. file.AsSpan(2)];
    }

    /// <summary>The same colours in the large colour space of a phone: without its profile they would look pale.</summary>
    public static byte[] WideColors()
    {
        using var scene = Scene();
        using var wide = scene.IccTransform("p3", inputProfile: "srgb");
        return wide.JpegsaveBuffer(q: 95);
    }

    public static byte[] ForPrint()
    {
        using var scene = Scene();
        using var ink = scene.IccTransform("cmyk", inputProfile: "srgb");
        return ink.JpegsaveBuffer(q: 95);
    }

    public static byte[] Transparent()
    {
        using var scene = Scene();
        using var alpha = Image.Black(30, 40).Join((Image.Black(30, 40) + 255).Cast(Enums.BandFormat.Uchar), Enums.Direction.Horizontal);
        using var both = scene.Bandjoin(alpha);
        return both.PngsaveBuffer();
    }

    /// <summary>One frame per corner of the scene, each for 120 ms, for ever.</summary>
    public static byte[] Animated(string format = ".gif", int side = 48)
    {
        using var strip = Image.Arrayjoin([.. Corners.Select(color => Field(color, side, side))], across: 1);
        using var frames = strip.Copy(interpretation: Enums.Interpretation.Srgb).Mutate(image =>
        {
            image.Set(GValue.GIntType, "page-height", side);
            image.Set(GValue.ArrayIntType, "delay", Enumerable.Repeat(120, 4).ToArray());
            image.Set(GValue.GIntType, "loop", 0);
        });
        return frames.WriteToBuffer(format);
    }

    /// <summary>60 frames of a million pixels in a small file: each of them would be allowed.</summary>
    public static byte[] ManyFrames()
    {
        // Different ones, or they would be stored as one.
        using var strip = Image.Arrayjoin(
            [.. Enumerable.Range(0, 60).Select(frame => Field(Corners[frame % 4], 1_000, 1_000))], across: 1);
        using var frames = strip.Mutate(image => image.Set(GValue.GIntType, "page-height", 1_000));
        return frames.GifsaveBuffer(effort: 1);
    }

    /// <summary>A PNG of less than 100 bytes that says it has 60,000 × 60,000 pixels: 10 GB when decoded.</summary>
    public static byte[] Bomb()
    {
        var size = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(size, 60_000);
        BinaryPrimitives.WriteUInt32BigEndian(size.AsSpan(4), 60_000);
        (size[8], size[9]) = (8, 2);
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zip.Write(new byte[1_000]);
        }

        return [0x89, .. "PNG\r\n\u001a\n"u8, .. Chunk("IHDR"u8, size), .. Chunk("IDAT"u8, packed.ToArray()), .. Chunk("IEND"u8, [])];
    }

    public static byte[] Of(int width, int height, string format)
    {
        using var scene = width > 1 && height > 1 ? Scene(width, height) : Field(_red, width, height).Copy(interpretation: Enums.Interpretation.Srgb);
        return scene.WriteToBuffer(format);
    }

    private static Image Field(double[] color, int width, int height) =>
        Image.Black(Math.Max(width, 1), Math.Max(height, 1), bands: 3).Linear([0.0], color).Cast(Enums.BandFormat.Uchar);

    private static byte[] Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        byte[] content = [.. type, .. data];
        var (length, checksum) = (new byte[4], new byte[4]);
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(checksum, Crc32.HashToUInt32(content));
        return [.. length, .. content, .. checksum];
    }
}
