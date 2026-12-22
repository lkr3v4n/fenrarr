using Fenrarr.Core;

namespace Fenrarr.Infrastructure.Files;

public sealed record FoundVolume(string Directory, VolumeFile File);

/// <summary>Archive files in a folder at one moment. Links are never followed and staging is skipped.</summary>
/// <param name="Unreadable">Directories that could not be listed, so nothing is known about what is below them.</param>
public sealed record FolderListing(IReadOnlyList<FoundVolume> Volumes, IReadOnlyList<string> Unreadable)
{
    private static readonly EnumerationOptions Options = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };

    /// <exception cref="IOException">The top directory cannot be read.</exception>
    public static FolderListing Read(string top, bool recursive)
    {
        var volumes = new List<FoundVolume>();
        var unreadable = new List<string>();
        var pending = new Stack<string>([top]);
        while (pending.TryPop(out var directory))
        {
            try
            {
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", Options))
                {
                    if (entry is DirectoryInfo)
                    {
                        if (recursive && !entry.Name.Equals(EntryPathValidator.StagingFolderName, StringComparison.OrdinalIgnoreCase))
                        {
                            pending.Push(entry.FullName);
                        }
                    }
                    else if (entry is FileInfo file && VolumeGrouper.IsVolume(file.Name) && TryRead(file) is { } volume)
                    {
                        volumes.Add(new(directory, volume));
                    }
                }
            }
            catch (Exception ex) when (directory != top && ex is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(directory);
            }
        }

        return new(volumes, unreadable);
    }

    /// <summary>Null when the file has just disappeared.</summary>
    public static VolumeFile? TryRead(FileInfo file)
    {
        try
        {
            file.Refresh();
            return file.Exists ? new(file.Name, file.Length, file.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
