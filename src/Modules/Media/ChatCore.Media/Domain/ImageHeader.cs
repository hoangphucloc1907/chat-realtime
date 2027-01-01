using System.Buffers.Binary;

namespace ChatCore.Media.Domain;

/// <summary>
/// Reads how large a picture will be from the beginning of its file, without decoding it. A client has to know that before
/// the processing is over, or the messages would jump when the picture arrives. Only a first answer: the processing has
/// the last word.
/// </summary>
/// <remarks>
/// A file is a list of parts, and what is wanted can lie behind large ones, such as a preview in the metadata. So this says
/// at which position it goes on, and somebody else reads there.
/// </remarks>
internal sealed class ImageHeader(string mime)
{
    /// <summary>So many bytes at a position are enough for everything but the metadata, of which more is needed.</summary>
    public const int PartBytes = 8 * 1024;

    private const int MaxSide = 1_000_000;
    private (int Width, int Height)? _size;
    private bool _isTurned;
    private bool _isOver;

    /// <summary>Where to read next; null when everything is known.</summary>
    public long? Next { get; private set; } = 0;

    /// <summary>Null when the file does not say it, or says something impossible.</summary>
    public (int Width, int Height)? Size =>
        _size is not ({ } width and > 0 and <= MaxSide, { } height and > 0 and <= MaxSide) ? null
        : _isTurned ? (height, width)
        : (width, height);

    /// <param name="part">The bytes at <see cref="Next"/>; fewer than asked for only at the end of the file.</param>
    public void Read(ReadOnlySpan<byte> part)
    {
        var position = Next ?? 0;
        // Several parts of the file usually lie in what was read.
        for (var index = 0; ;)
        {
            var next = mime switch
            {
                "image/jpeg" => ReadJpeg(part[index..], position + index),
                "image/png" => ReadPng(part[index..], position + index),
                "image/webp" => ReadWebp(part[index..], position + index),
                "image/gif" => ReadGif(part),
                _ => null,
            };
            if (_isOver || next is not { } at || at <= position + index)
            {
                Next = null;
                return;
            }

            if (at - position > part.Length - 32)
            {
                Next = at;
                return;
            }

            index = (int)(at - position);
        }
    }

    /// <summary>Segments of a marker, a length and data, until the one with the size (ITU T.81, B.2.2).</summary>
    private long? ReadJpeg(ReadOnlySpan<byte> at, long position)
    {
        if (position == 0)
        {
            return 2;
        }

        if (at.Length < 9 || at[0] != 0xFF)
        {
            return null;
        }

        if (at[1] == 0xFF)
        {
            return position + 1; // Filled up.
        }

        var length = BinaryPrimitives.ReadUInt16BigEndian(at[2..]);
        switch (at[1])
        {
            case >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC):
                _size = (BinaryPrimitives.ReadUInt16BigEndian(at[7..]), BinaryPrimitives.ReadUInt16BigEndian(at[5..]));
                _isOver = true;
                return null;
            case 0xD9 or 0xDA:
                return null; // The picture itself begins, without a size before it.
            case 0xE1 when at.Length > 10 && at[4..].StartsWith("Exif\0\0"u8):
                ReadOrientation(at[10..]);
                break;
        }

        return position + 2 + length;
    }

    /// <summary>Chunks of a length, a type, data and a checksum (PNG, clause 5.3).</summary>
    private long? ReadPng(ReadOnlySpan<byte> at, long position)
    {
        if (position == 0)
        {
            return 8;
        }

        if (at.Length < 16)
        {
            return null;
        }

        var type = at[4..8];
        if (type.SequenceEqual("IHDR"u8))
        {
            _size = ((int, int))(
                BinaryPrimitives.ReadUInt32BigEndian(at[8..]), BinaryPrimitives.ReadUInt32BigEndian(at[12..]));
        }
        else if (type.SequenceEqual("eXIf"u8))
        {
            ReadOrientation(at[8..]);
        }
        else if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8))
        {
            return null;
        }

        return position + 12 + BinaryPrimitives.ReadUInt32BigEndian(at);
    }

    /// <summary>Chunks of a type, a length and data, filled up to an even length (RFC 9649).</summary>
    private long? ReadWebp(ReadOnlySpan<byte> at, long position)
    {
        if (position == 0)
        {
            return 12;
        }

        if (at.Length < 18)
        {
            return null;
        }

        var type = at[..4];
        var data = at[8..];
        var hasMore = _size is not null;
        if (type.SequenceEqual("VP8X"u8))
        {
            _size = (1 + ReadUInt24(data[4..]), 1 + ReadUInt24(data[7..]));
            hasMore = (data[0] & 0x08) != 0; // There is EXIF, usually at the end.
        }
        else if (type.SequenceEqual("EXIF"u8))
        {
            ReadOrientation(data.StartsWith("Exif\0\0"u8) ? data[6..] : data);
            return null;
        }
        else if (_size is null && type.SequenceEqual("VP8L"u8))
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
            _size = ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        else if (_size is null && type.SequenceEqual("VP8 "u8))
        {
            _size = (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF);
        }

        var length = (long)BinaryPrimitives.ReadUInt32LittleEndian(at[4..]);
        return hasMore ? position + 8 + length + (length & 1) : null;
    }

    private long? ReadGif(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 10)
        {
            _size = (BinaryPrimitives.ReadUInt16LittleEndian(head[6..]), BinaryPrimitives.ReadUInt16LittleEndian(head[8..]));
        }

        return null;
    }

    /// <summary>Tag 0x0112 in the first directory; 5 to 8 lie on their side (EXIF 4.6.4, TIFF 6.0).</summary>
    private void ReadOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8 || !(tiff.StartsWith("II"u8) || tiff.StartsWith("MM"u8)))
        {
            return;
        }

        var isLittle = tiff[0] == (byte)'I';
        var start = isLittle ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (start > tiff.Length - 2)
        {
            return;
        }

        var directory = tiff[(int)start..];
        int count = ReadUInt16(directory, isLittle);
        for (var entry = 0; entry < count && 2 + ((entry + 1) * 12) <= directory.Length; entry++)
        {
            var at = directory[(2 + (entry * 12))..];
            if (ReadUInt16(at, isLittle) == 0x0112)
            {
                _isTurned = ReadUInt16(at[8..], isLittle) is >= 5 and <= 8;
                return;
            }
        }
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> at, bool isLittle) =>
        isLittle ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at);

    private static int ReadUInt24(ReadOnlySpan<byte> at) => at[0] | (at[1] << 8) | (at[2] << 16);
}
