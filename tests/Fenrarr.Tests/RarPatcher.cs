using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;

namespace Fenrarr.Tests;

/// <summary>
/// Turns a real RAR into a hostile one by changing a file header and recalculating the header checksum. The rar
/// tool will not normally write such names. Only the edited header is artificial.
/// </summary>
internal static class RarPatcher
{
    /// <summary>Replaces an entry name with another of the same length.</summary>
    public static byte[] RenameEntry(byte[] archive, string oldName, string newName)
    {
        Assert.Equal(oldName.Length, newName.Length);
        return Patch(archive, header =>
        {
            foreach (var stored in new[] { oldName, oldName.Replace('/', '\\') })
            {
                var at = header.IndexOf(Encoding.ASCII.GetBytes(stored));
                if (at >= 0)
                {
                    Encoding.ASCII.GetBytes(newName).CopyTo(header[at..]);
                    return true;
                }
            }

            return false;
        });
    }

    /// <summary>Gives the first RAR4 file entry the Unix mode of a symlink.</summary>
    public static byte[] MakeRar4Symlink(byte[] archive) => Patch(archive, header =>
    {
        const int fileHeader = 0x74;
        const int hostOsOffset = 15;
        const int attributesOffset = 28;
        if (header[2] != fileHeader)
        {
            return false;
        }

        header[hostOsOffset] = 3; // Unix
        BinaryPrimitives.WriteUInt32LittleEndian(header[attributesOffset..], 0xA1FF);
        return true;
    });

    private delegate bool Edit(Span<byte> header);

    private static byte[] Patch(byte[] archive, Edit edit)
    {
        var copy = archive.ToArray();
        var isRar5 = copy[6] == 1;
        var position = isRar5 ? 8 : 7;
        while (position < copy.Length)
        {
            var (headerLength, dataLength) = isRar5 ? MeasureRar5(copy, position) : MeasureRar4(copy, position);
            var header = copy.AsSpan(position, headerLength);
            if (edit(header))
            {
                if (isRar5)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(header, Crc32.HashToUInt32(header[4..]));
                }
                else
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)Crc32.HashToUInt32(header[2..]));
                }

                return copy;
            }

            position += headerLength + (int)dataLength;
        }

        throw new InvalidOperationException("No header matched.");
    }

    private static (int Header, long Data) MeasureRar4(byte[] bytes, int position)
    {
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(position + 3));
        var size = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(position + 5));
        return (size, (flags & 0x8000) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 7)) : 0);
    }

    private static (int Header, long Data) MeasureRar5(byte[] bytes, int position)
    {
        var at = position + 4;
        var size = ReadVInt(bytes, ref at);
        var length = at - position + (int)size;
        ReadVInt(bytes, ref at); // type
        var flags = ReadVInt(bytes, ref at);
        if ((flags & 1) != 0)
        {
            ReadVInt(bytes, ref at); // extra area size
        }

        return (length, (flags & 2) != 0 ? ReadVInt(bytes, ref at) : 0);
    }

    private static long ReadVInt(byte[] bytes, ref int at)
    {
        long value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = bytes[at++];
            value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return value;
            }
        }
    }
}
