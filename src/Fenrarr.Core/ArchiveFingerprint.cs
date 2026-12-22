using System.Security.Cryptography;
using System.Text;

namespace Fenrarr.Core;

/// <summary>What is known about a volume without reading it.</summary>
public sealed record VolumeFile(string Name, long Size, long ModifiedTicks);

public static class ArchiveFingerprint
{
    /// <summary>Changes when any volume is added, removed, renamed, resized or modified.</summary>
    public static string Compute(string directory, IEnumerable<VolumeFile> volumes)
    {
        // NUL cannot occur in a path, so the parts cannot run into each other.
        var text = string.Join('\0', volumes.Select(v => $"{v.Name}\0{v.Size}\0{v.ModifiedTicks}").Prepend(directory));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
