using System.Diagnostics;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Domain;
using ChatCore.Media.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using NetVips;

namespace ChatCore.IntegrationTests;

/// <summary>FR-043, BR-012, TH-06, TH-27: what the processing makes of real files (ADR-0012 §4). The real program runs.</summary>
public sealed class FR043_ImageProcessingTests
{
    private static readonly ThumbnailSize _message = ThumbnailSize.For(AttachmentPurpose.Message);
    private readonly ChildProcessImageProcessor _processor = new(NullLogger<ChildProcessImageProcessor>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<ProcessedImage> ProcessAsync(byte[] file, string mime, ThumbnailSize? thumbnail = null)
    {
        var (image, reason) = await _processor.ProcessAsync(file, mime, thumbnail ?? _message, Token);
        Assert.True(image is not null, reason);
        return image;
    }

    private static Image Open(ReadOnlyMemory<byte> file, string options = "") => Image.NewFromBuffer(file.ToArray(), options);

    private static void AssertColors(Image image, double tolerance)
    {
        var found = Pictures.CornersOf(image);
        for (var corner = 0; corner < 4; corner++)
        {
            for (var band = 0; band < 3; band++)
            {
                Assert.InRange(
                    found[corner][band], Pictures.Corners[corner][band] - tolerance, Pictures.Corners[corner][band] + tolerance);
            }
        }
    }

    private static (int Width, int Height)? ReadHeader(byte[] file, string mime)
    {
        var header = new ImageHeader(mime);
        for (var reads = 0; header.Next is { } position && position < file.Length; reads++)
        {
            Assert.InRange(reads, 0, 32);
            var end = (int)Math.Min(file.Length, position + ImageHeader.PartBytes);
            header.Read(file.AsSpan((int)position, end - (int)position));
        }

        return header.Size;
    }

    [Theory]
    [InlineData(".jpg", "image/jpeg")]
    [InlineData(".png", "image/png")]
    [InlineData(".webp", "image/webp")]
    public async Task Nothing_in_the_copies_says_where_or_by_whom_a_picture_was_taken(string format, string mime)
    {
        var file = Pictures.WithMetadata(format);
        using (var before = Open(file))
        {
            // The file of the test is as dangerous as it should be.
            Assert.Contains(before.GetFields(), field => field.Contains("GPSLatitude", StringComparison.Ordinal));
        }

        var image = await ProcessAsync(file, mime);

        foreach (var copy in (ReadOnlyMemory<byte>[])[image.File, image.Thumbnail])
        {
            using var after = Open(copy);
            Assert.DoesNotContain(after.GetFields(), field =>
                field.StartsWith("exif", StringComparison.Ordinal) || field is "xmp-data" or "iptc-data" or "icc-profile-data"
                || field.Contains("comment", StringComparison.Ordinal) || field == "orientation");
            foreach (var secret in (string[])["Secret", "Exif", "Photoshop", "xmpmeta", "GPS", "eXIf", "ICC_PROFILE", "iCCP"])
            {
                Assert.True(copy.Span.IndexOf(System.Text.Encoding.ASCII.GetBytes(secret)) < 0, secret);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Picture_stands_upright_however_the_camera_was_held(int orientation)
    {
        var file = Pictures.Turned(orientation);

        var image = await ProcessAsync(file, "image/jpeg");

        Assert.Equal((60, 40), (image.Width, image.Height));
        Assert.Equal((60, 40), ReadHeader(file, "image/jpeg")); // And the client knew it before.
        using var copy = Open(image.File);
        Assert.Equal((60, 40), (copy.Width, copy.Height));
        AssertColors(copy, 12);
        using var thumbnail = Open(image.Thumbnail);
        AssertColors(thumbnail, 12);
    }

    [Theory]
    [InlineData(".webp", "image/webp")]
    [InlineData(".png", "image/png")]
    public async Task Orientation_also_counts_in_other_formats(string format, string mime)
    {
        var file = Pictures.Turned(6, format);

        var image = await ProcessAsync(file, mime);

        Assert.Equal((60, 40), (image.Width, image.Height));
        Assert.Equal((60, 40), ReadHeader(file, mime));
    }

    [Fact]
    public async Task Colours_stay_as_they_were_without_their_profile()
    {
        var wide = await ProcessAsync(Pictures.WideColors(), "image/jpeg");
        using var ofWide = Open(wide.File);
        AssertColors(ofWide, 12);

        // Ink cannot show all of these colours, so the file is compared with what it shows itself.
        var print = Pictures.ForPrint();
        using var ink = Open(print);
        Assert.Equal(Enums.Interpretation.Cmyk, ink.Interpretation);
        using var shown = ink.IccTransform("srgb", embedded: true);
        var expected = Pictures.CornersOf(shown);
        var copied = await ProcessAsync(print, "image/jpeg");
        using var ofPrint = Open(copied.File);
        Assert.Equal((Enums.Interpretation.Srgb, 3), (ofPrint.Interpretation, ofPrint.Bands));
        var found = Pictures.CornersOf(ofPrint);
        Assert.All(Enumerable.Range(0, 12), index =>
            Assert.InRange(found[index / 3][index % 3], expected[index / 3][index % 3] - 8, expected[index / 3][index % 3] + 8));
        Assert.True(found[0][0] > 180 && found[0][2] < 90, "Red is not red any more");
    }

    [Fact]
    public async Task Transparent_stays_transparent()
    {
        var image = await ProcessAsync(Pictures.Transparent(), "image/png");

        foreach (var file in (ReadOnlyMemory<byte>[])[image.File, image.Thumbnail])
        {
            using var copy = Open(file);
            Assert.Equal(4, copy.Bands);
            Assert.Equal(0, copy.Getpoint(5, 20)[3]);
            Assert.Equal(255, copy.Getpoint(55, 20)[3]);
        }
    }

    [Theory]
    [InlineData(".gif", "image/gif")]
    [InlineData(".webp", "image/webp")]
    public async Task Moving_picture_keeps_moving_and_its_thumbnail_stands_still(string format, string mime)
    {
        var file = Pictures.Animated(format);

        var image = await ProcessAsync(file, mime);

        Assert.Equal((48, 48), (image.Width, image.Height));
        Assert.Equal((48, 48), ReadHeader(file, mime));
        using var copy = Open(image.File, "n=-1");
        Assert.Equal(4, copy.Get("n-pages"));
        Assert.Equal(0, copy.Get("loop"));
        Assert.All((int[])copy.Get("delay"), delay => Assert.Equal(120, delay));
        for (var frame = 0; frame < 4; frame++)
        {
            Assert.InRange(copy.Getpoint(24, (48 * frame) + 24)[0], Pictures.Corners[frame][0] - 15, Pictures.Corners[frame][0] + 15);
        }

        using var thumbnail = Open(image.Thumbnail);
        Assert.False(thumbnail.Contains("n-pages"));
        Assert.Equal((48, 48), (thumbnail.Width, thumbnail.Height));
        Assert.InRange(thumbnail.Getpoint(24, 24)[0], Pictures.Corners[0][0] - 15, Pictures.Corners[0][0] + 15);
    }

    [Theory]
    [InlineData(1, 1, ".jpg", "image/jpeg", 1, 1)]
    [InlineData(1, 1, ".gif", "image/gif", 1, 1)]
    [InlineData(1, 1, ".webp", "image/webp", 1, 1)]
    [InlineData(20_000, 2, ".png", "image/png", 640, 1)]
    [InlineData(2, 20_000, ".png", "image/png", 1, 640)]
    [InlineData(1_500, 1_000, ".jpg", "image/jpeg", 640, 427)]
    [InlineData(1_000, 1_500, ".webp", "image/webp", 427, 640)]
    [InlineData(300, 200, ".jpg", "image/jpeg", 300, 200)]
    public async Task Any_shape_has_a_thumbnail_that_is_never_larger_than_the_picture(
        int width, int height, string format, string mime, int thumbnailWidth, int thumbnailHeight)
    {
        var file = Pictures.Of(width, height, format);

        var image = await ProcessAsync(file, mime);

        Assert.Equal((width, height), (image.Width, image.Height));
        Assert.Equal((width, height), ReadHeader(file, mime));
        using var thumbnail = Open(image.Thumbnail);
        Assert.Equal((thumbnailWidth, thumbnailHeight), (thumbnail.Width, thumbnail.Height));
    }

    [Fact]
    public async Task Profile_picture_gets_a_square_out_of_the_middle()
    {
        var image = await ProcessAsync(Pictures.Of(1_200, 600, ".jpg"), "image/jpeg", ThumbnailSize.For(AttachmentPurpose.Avatar));

        using var thumbnail = Open(image.Thumbnail);
        Assert.Equal((256, 256), (thumbnail.Width, thumbnail.Height));
        AssertColors(thumbnail, 12);
    }

    [Fact]
    public async Task Bombs_are_refused_before_they_are_decoded()
    {
        var bomb = Pictures.Bomb();
        Assert.InRange(bomb.Length, 60, 150);
        // Before the clock starts: drawing 60 million pixels is the work of this test.
        var frames = Pictures.ManyFrames();
        var started = Stopwatch.GetTimestamp();

        var results = new[]
        {
            await _processor.ProcessAsync(bomb, "image/png", _message, Token),
            await _processor.ProcessAsync(frames, "image/gif", _message, Token),
        };

        Assert.All(results, result => Assert.Equal((null, RejectReason.TooManyPixels), (result.Image, result.RejectReason)));
        Assert.InRange(Stopwatch.GetElapsedTime(started), TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Broken_files_are_refused()
    {
        var photo = Pictures.Of(400, 300, ".jpg");
        var drawing = Pictures.Of(400, 300, ".png");
        (byte[] File, string Mime)[] broken =
        [
            (photo[..(photo.Length / 2)], "image/jpeg"),
            (drawing[..(drawing.Length / 2)], "image/png"),
            ([0xFF, 0xD8, 0xFF, 0xE0, 0, 4], "image/jpeg"),
            ([.. "GIF89a"u8, .. new byte[40]], "image/gif"),
            ([.. "RIFF"u8, 200, 0, 0, 0, .. "WEBPVP8 "u8, .. new byte[50]], "image/webp"),
            (photo, "image/png"), // Nobody guesses another type than the one that was checked.
            ("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), "image/svg+xml"),
        ];

        foreach (var (file, mime) in broken)
        {
            var result = await _processor.ProcessAsync(file, mime, _message, Token);

            Assert.Equal((null, RejectReason.Unreadable), (result.Image, result.RejectReason));
            _ = ReadHeader(file, mime); // Ends, whatever it finds.
        }
    }

    /// <summary>A program that is missing, or ends before it has begun, says nothing about the file.</summary>
    [Theory]
    [InlineData("ChatCore.Migrator.dll")]
    [InlineData("missing.dll")]
    public async Task Decoder_that_does_not_start_refuses_nothing(string program)
    {
        var broken = new ChildProcessImageProcessor(
            NullLogger<ChildProcessImageProcessor>.Instance, program, TimeSpan.FromSeconds(20));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            broken.ProcessAsync(Pictures.Of(40, 30, ".jpg"), "image/jpeg", _message, Token));
    }

    [Fact]
    public async Task Decoder_that_does_not_end_is_stopped()
    {
        var slow = new ChildProcessImageProcessor(
            NullLogger<ChildProcessImageProcessor>.Instance, "ChatCore.ImageProcessor.dll", TimeSpan.FromMilliseconds(20));

        var result = await slow.ProcessAsync(Pictures.Of(400, 300, ".jpg"), "image/jpeg", _message, Token);

        Assert.Equal((null, RejectReason.TooSlow), (result.Image, result.RejectReason));
    }

    /// <summary>A screenshot with a list of colours would otherwise become several times as large.</summary>
    [Fact]
    public async Task Picture_with_a_list_of_colours_keeps_it_and_its_colours()
    {
        using var steps = Image.Xyz(1_200, 800)[0].Linear([0.2], [0.0]).Cast(Enums.BandFormat.Uchar);
        using var drawing = steps.Bandjoin([steps.Invert(), steps]).Copy(interpretation: Enums.Interpretation.Srgb);
        var file = drawing.PngsaveBuffer(palette: true, dither: 0);

        var image = await ProcessAsync(file, "image/png");

        Assert.InRange(image.File.Length, 1, file.Length * 2);
        using var before = Open(file);
        using var after = Open(image.File);
        Assert.Equal(0, (before - after).Abs().Max());
    }

    [Fact]
    public void Size_is_found_behind_large_metadata()
    {
        Assert.Equal((60, 40), ReadHeader(Pictures.WithMetadata(), "image/jpeg")); // Behind a preview of 40 KB.
        Assert.Null(ReadHeader(new byte[100], "image/jpeg"));
        Assert.Null(ReadHeader([.. "GIF89a"u8, 0, 0, 0, 0], "image/gif"));
        Assert.Null(ReadHeader(Pictures.Bomb()[..20], "image/png"));
    }
}
