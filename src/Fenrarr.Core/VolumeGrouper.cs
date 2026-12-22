using System.Globalization;
using System.Text.RegularExpressions;

namespace Fenrarr.Core;

/// <summary>Groups the file names of one directory into archive sets.</summary>
public static partial class VolumeGrouper
{
    private enum Scheme
    {
        Zip,
        RarPart,
        RarLegacy,
    }

    private sealed record Volume(string FileName, string BaseName, Scheme Scheme, int Index);

    [GeneratedRegex(@"^(?<name>.+)\.part(?<n>[0-9]{1,5})\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartRegex();

    [GeneratedRegex(@"^(?<name>.+)\.(?<letter>[r-y])(?<n>[0-9]{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyRegex();

    [GeneratedRegex(@"^(?<name>.+)\.z[0-9]{2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SplitZipRegex();

    /// <summary>True for any name that could be a volume of an archive.</summary>
    public static bool IsVolume(string fileName) => !TempFileFilter.IsTemporary(fileName) && Parse(fileName) is not null;

    public static IReadOnlyList<ArchiveSet> Group(IEnumerable<string> fileNames) =>
        fileNames
            .Where(f => !TempFileFilter.IsTemporary(f))
            .Select(Parse)
            .OfType<Volume>()
            .GroupBy(v => (v.Scheme, Name: v.BaseName.ToUpperInvariant()))
            .Select(g => Build(g.Key.Scheme, [.. g.OrderBy(v => v.Index).ThenBy(v => v.FileName, StringComparer.Ordinal)]))
            .OfType<ArchiveSet>()
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static Volume? Parse(string file)
    {
        if (PartRegex().Match(file) is { Success: true } part && Number(part) > 0)
        {
            return new(file, part.Groups["name"].Value, Scheme.RarPart, Number(part) - 1);
        }

        if (file.Length > 4 && file.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
        {
            return new(file, file[..^4], Scheme.RarLegacy, 0);
        }

        if (LegacyRegex().Match(file) is { Success: true } legacy)
        {
            var letter = char.ToLowerInvariant(legacy.Groups["letter"].Value[0]);
            return new(file, legacy.Groups["name"].Value, Scheme.RarLegacy, ((letter - 'r') * 100) + Number(legacy) + 1);
        }

        if (file.Length > 4 && file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return new(file, file[..^4], Scheme.Zip, int.MaxValue); // In a split zip, ".zip" is the last volume.
        }

        return SplitZipRegex().Match(file) is { Success: true } split
            ? new(file, split.Groups["name"].Value, Scheme.Zip, 0)
            : null;
    }

    private static int Number(Match match) =>
        int.Parse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static ArchiveSet? Build(Scheme scheme, List<Volume> volumes)
    {
        var name = volumes[0].BaseName;
        var key = $"{scheme}:{name.ToUpperInvariant()}";
        var files = volumes.Select(v => v.FileName).ToList();
        var format = scheme == Scheme.Zip ? ArchiveFormat.Zip : ArchiveFormat.Rar;

        if (scheme == Scheme.Zip && volumes.Any(v => v.Index == 0))
        {
            return new(key, name, format, files, [], "Split zip archives are not supported.");
        }

        // ".s01" and the like are common in unrelated names, so they only count alongside a .rar or .rNN file.
        if (scheme == Scheme.RarLegacy && volumes[0].Index > 100)
        {
            return null;
        }

        if (volumes.DistinctBy(v => v.Index).Count() != volumes.Count)
        {
            return new(key, name, format, files, [], "Two files claim to be the same volume.");
        }

        return new(key, name, format, files, scheme == Scheme.Zip ? [] : FindGaps(scheme, name, volumes));
    }

    private static List<string> FindGaps(Scheme scheme, string name, List<Volume> volumes)
    {
        var present = volumes.Select(v => v.Index).ToHashSet();
        var width = scheme == Scheme.RarPart ? volumes.Min(v => PartRegex().Match(v.FileName).Groups["n"].Length) : 0;

        return Enumerable.Range(0, volumes[^1].Index)
            .Where(i => !present.Contains(i))
            .Select(i => scheme == Scheme.RarPart
                ? $"{name}.part{(i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0')}.rar"
                : i == 0 ? $"{name}.rar" : $"{name}.{(char)('r' + ((i - 1) / 100))}{(i - 1) % 100:D2}")
            .ToList();
    }
}
