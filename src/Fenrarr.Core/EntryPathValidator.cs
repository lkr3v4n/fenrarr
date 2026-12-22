using System.Text;

namespace Fenrarr.Core;

/// <summary>Turns an untrusted archive entry name into a safe relative path, or explains why it is not one.</summary>
public static class EntryPathValidator
{
    public const string StagingFolderName = ".fenrarr-staging";

    private const int MaxSegmentBytes = 255;

    /// <param name="root">Absolute directory that the entry must stay inside.</param>
    /// <param name="entryName">Name exactly as stored in the archive.</param>
    /// <param name="relativePath">Normalised path; empty when the entry is the root itself.</param>
    /// <param name="error">Reason for rejection, or null.</param>
    public static bool TryResolve(string root, string? entryName, out string relativePath, out string? error)
    {
        relativePath = "";
        error = Check(entryName, out var segments);
        if (error is not null)
        {
            return false;
        }

        var candidate = Path.Combine([.. segments]);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.GetFullPath(Path.Combine(fullRoot, candidate));

        // The rules above should already guarantee this. It is checked again on the real resolved path.
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.Equals(fullRoot, comparison) && !full.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison))
        {
            error = "path leaves the extraction folder";
            return false;
        }

        relativePath = candidate;
        return true;
    }

    private static string? Check(string? entryName, out List<string> segments)
    {
        segments = [];
        if (string.IsNullOrEmpty(entryName))
        {
            return "empty name";
        }

        if (entryName.Contains('\0'))
        {
            return "name contains a NUL character";
        }

        // Archives made on Windows may use '\', so both are separators on every platform.
        var name = entryName.Replace('\\', '/');
        if (name[0] == '/' || (name.Length >= 2 && char.IsAsciiLetter(name[0]) && name[1] == ':'))
        {
            return "absolute path";
        }

        foreach (var segment in name.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                return "path contains '..'";
            }

            if (segment.Equals(StagingFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return "reserved name";
            }

            if (Encoding.UTF8.GetByteCount(segment) > MaxSegmentBytes)
            {
                return "name is too long";
            }

            if (OperatingSystem.IsWindows() && segment.Contains(':'))
            {
                return "name contains ':'";
            }

            segments.Add(segment);
        }

        return null;
    }
}
