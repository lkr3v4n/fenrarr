using Fenrarr.Core;

namespace Fenrarr.Infrastructure.Files;

/// <summary>The one directory tree that Fenrarr may touch, checked with every link resolved.</summary>
public sealed class DataRoot(FenrarrOptions options)
{
    private const int MaxLinks = 40;

    public string FullPath { get; } = Resolve(options.DataPath);

    public bool Contains(string path) => PathRules.IsInside(FullPath, Resolve(path));

    /// <summary>Resolves links in every part of the path. Parts that do not exist are kept as they are.</summary>
    public static string Resolve(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        var remaining = new Stack<string>();
        Push(remaining, full[current.Length..]);

        var links = 0;
        while (remaining.TryPop(out var part))
        {
            if (part == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, part);
            if (new DirectoryInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                throw new IOException($"Too many links in '{path}'.");
            }

            if (Path.IsPathRooted(target))
            {
                current = Path.GetPathRoot(Path.GetFullPath(target))!;
                target = Path.GetFullPath(target)[current.Length..];
            }

            Push(remaining, target);
        }

        return current;
    }

    private static void Push(Stack<string> stack, string relative)
    {
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts.Reverse().Where(p => p != "."))
        {
            stack.Push(part);
        }
    }
}
