namespace Fenrarr.Core;

public static class PathRules
{
    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static StringComparer Comparer { get; } = StringComparer.FromComparison(Comparison);

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or below it. Both must be full paths.</summary>
    public static bool IsInside(string root, string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(root);
        var prefix = Path.EndsInDirectorySeparator(trimmed) ? trimmed : trimmed + Path.DirectorySeparatorChar;
        return Path.TrimEndingDirectorySeparator(path).Equals(trimmed, Comparison) || path.StartsWith(prefix, Comparison);
    }
}
