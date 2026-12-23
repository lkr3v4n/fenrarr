using Fenrarr.Infrastructure;

namespace Fenrarr.Web.Logging;

/// <summary>The daily log files that can be downloaded.</summary>
public sealed class LogFiles(FenrarrOptions options)
{
    public IReadOnlyList<FileInfo> List() => Directory.Exists(options.LogsPath)
        ? [.. new DirectoryInfo(options.LogsPath).EnumerateFiles("fenrarr-*.log").Where(f => f.LinkTarget is null).OrderByDescending(f => f.Name, StringComparer.Ordinal)]
        : [];

    /// <summary>Null unless the name is exactly one of the listed files, so no path can be passed in.</summary>
    public FileStream? Open(string name)
    {
        var file = List().FirstOrDefault(f => f.Name == name);
        return file is null ? null : new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }
}
