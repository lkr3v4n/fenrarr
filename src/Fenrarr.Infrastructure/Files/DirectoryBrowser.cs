using Fenrarr.Core;

namespace Fenrarr.Infrastructure.Files;

/// <param name="Parent">Null at the data root.</param>
/// <param name="Problem">Set when the directory cannot be shown. The rest is then empty.</param>
public sealed record DirectoryView(string Path, string? Parent, IReadOnlyList<string> Names, string? Problem = null);

/// <summary>Lists directories for the user to choose from, never outside the data root.</summary>
public sealed class DirectoryBrowser(DataRoot dataRoot)
{
    public const int MaxNames = 1000;

    /// <param name="path">Full path, or null for the data root. It comes from the browser, so it is not trusted.</param>
    public DirectoryView List(string? path)
    {
        try
        {
            var full = string.IsNullOrEmpty(path) ? dataRoot.FullPath : DataRoot.Resolve(path);
            if (!Path.IsPathFullyQualified(full) || !PathRules.IsInside(dataRoot.FullPath, full))
            {
                return Refuse("That directory is outside the data root.");
            }

            var names = new DirectoryInfo(full).EnumerateDirectories()
                .Where(d => d.Name != EntryPathValidator.StagingFolderName && (d.LinkTarget is null || dataRoot.Contains(d.FullName)))
                .Select(d => d.Name)
                .Take(MaxNames)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var isRoot = Path.TrimEndingDirectorySeparator(full).Equals(Path.TrimEndingDirectorySeparator(dataRoot.FullPath), PathRules.Comparison);
            return new(full, isRoot ? null : Path.GetDirectoryName(full), names);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Refuse("That directory cannot be read.");
        }
    }

    private DirectoryView Refuse(string problem) => new(dataRoot.FullPath, null, [], problem);
}
