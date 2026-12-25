using System.Buffers.Binary;

namespace ChatCore.Media.Domain;

/// <summary>Where the list of files of a ZIP archive is; it stands at its end (APPNOTE.TXT 4.3.16).</summary>
internal readonly record struct ZipDirectory(long Offset, int Length)
{
    /// <summary>The largest possible end record: 22 bytes and a comment.</summary>
    public const int MaxEndBytes = 22 + ushort.MaxValue;

    /// <summary>Longer lists are cut; the name that decides stands near the beginning.</summary>
    private const int MaxLength = 1024 * 1024;

    /// <param name="end">The last bytes of the file, up to <see cref="MaxEndBytes"/>.</param>
    /// <param name="fileSize">The size of the whole file.</param>
    /// <returns>Null when there is no end record that fits the file.</returns>
    public static ZipDirectory? Find(ReadOnlySpan<byte> end, long fileSize)
    {
        var position = end.LastIndexOf("PK\u0005\u0006"u8);
        if (position < 0 || end.Length - position < 22)
        {
            return null;
        }

        var length = BinaryPrimitives.ReadUInt32LittleEndian(end[(position + 12)..]);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(end[(position + 16)..]);
        return offset + (long)length <= fileSize ? new ZipDirectory(offset, (int)Math.Min(length, MaxLength)) : null;
    }
}
