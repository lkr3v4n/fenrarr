namespace Fenrarr.Core;

/// <summary>Recognises files that a downloader is still writing.</summary>
public static class TempFileFilter
{
    private static readonly string[] Suffixes = [".part", ".partial", ".!qB", ".!ut", ".crdownload", ".tmp"];

    // Only the final suffix counts, so "name.part01.rar" is not a temp file but "name.part01.rar.part" is.
    public static bool IsTemporary(string fileName) =>
        Suffixes.Any(s => fileName.EndsWith(s, StringComparison.OrdinalIgnoreCase));
}
