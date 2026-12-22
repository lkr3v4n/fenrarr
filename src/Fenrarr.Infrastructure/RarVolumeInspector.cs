using System.Buffers.Binary;
using System.IO.Hashing;

namespace Fenrarr.Infrastructure;

/// <summary>Reads the few RAR facts that SharpCompress does not expose.</summary>
internal static class RarVolumeInspector
{
    private const int EndOfArchiveFlagNextVolume = 0x01;
    private const int TailLength = 512;

    public static bool IsRar5(string path)
    {
        Span<byte> head = stackalloc byte[8];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length
            && head.SequenceEqual("Rar!\x1A\x07\x01\0"u8);
    }

    /// <summary>True for a RAR4 archive whose headers are encrypted. A wrong password then only shows as damage.</summary>
    public static bool HasEncryptedRar4Headers(string path)
    {
        const int archiveHeaderType = 0x73;
        const int passwordFlag = 0x0080;

        // Signature (7), CRC16, type, flags (2).
        Span<byte> head = stackalloc byte[12];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length
            && head.StartsWith("Rar!\x1A\x07\0"u8)
            && head[9] == archiveHeaderType
            && (BinaryPrimitives.ReadUInt16LittleEndian(head[10..]) & passwordFlag) != 0;
    }

    /// <summary>
    /// True when the volume's end-of-archive block says that another volume follows. This catches a missing last
    /// volume even when no file happens to be split across the boundary. False when the block is absent or encrypted.
    /// </summary>
    public static bool SaysAnotherVolumeFollows(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> buffer = stackalloc byte[(int)Math.Min(stream.Length, TailLength)];
        stream.Seek(-buffer.Length, SeekOrigin.End);
        stream.ReadExactly(buffer);

        // The block is the last thing in the volume, but it can be followed by zero padding.
        for (var start = buffer.Length - 7; start >= 0; start--)
        {
            ReadOnlySpan<byte> tail = buffer[start..];
            if (TryReadRar5EndBlock(tail, out var length, out var flags) || TryReadRar4EndBlock(tail, out length, out flags))
            {
                return !tail[length..].ContainsAnyExcept((byte)0) && (flags & EndOfArchiveFlagNextVolume) != 0;
            }
        }

        return false;
    }

    /// <summary>CRC32, header size 3, type 5, header flags, end flags.</summary>
    private static bool TryReadRar5EndBlock(ReadOnlySpan<byte> bytes, out int length, out int flags)
    {
        length = 8;
        flags = bytes.Length >= length ? bytes[7] : 0;
        return bytes.Length >= length
            && bytes[4] == 3
            && bytes[5] == 5
            && Crc32.HashToUInt32(bytes[4..length]) == BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    /// <summary>CRC16, type 0x7B, flags (2), size (2), then optional fields that depend on the flags.</summary>
    private static bool TryReadRar4EndBlock(ReadOnlySpan<byte> bytes, out int length, out int flags)
    {
        length = BinaryPrimitives.ReadUInt16LittleEndian(bytes[5..]);
        flags = bytes[3];
        return bytes[2] == 0x7B
            && length >= 7
            && length <= bytes.Length
            && (ushort)Crc32.HashToUInt32(bytes[2..length]) == BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }
}
