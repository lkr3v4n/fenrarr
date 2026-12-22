namespace Fenrarr.Core;

public enum ArchiveFormat
{
    Zip,
    Rar,
}

/// <summary>All the volumes in one directory that make up a single archive.</summary>
/// <param name="Key">Identifies the set within its directory, whichever volumes are present.</param>
/// <param name="Name">Archive name without volume or archive extensions.</param>
/// <param name="Volumes">File names that are present, in volume order.</param>
/// <param name="MissingVolumes">Names of gaps that can be seen from the numbering. A missing <em>last</em>
/// volume cannot be seen here; the extractor detects it from the archive headers.</param>
/// <param name="UnsupportedReason">Set when the archive must be reported rather than extracted.</param>
public sealed record ArchiveSet(
    string Key,
    string Name,
    ArchiveFormat Format,
    IReadOnlyList<string> Volumes,
    IReadOnlyList<string> MissingVolumes,
    string? UnsupportedReason = null);
