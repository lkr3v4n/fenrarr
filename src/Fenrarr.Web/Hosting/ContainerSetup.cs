using System.Runtime.InteropServices;
using Fenrarr.Infrastructure;

namespace Fenrarr.Web.Hosting;

/// <summary>A problem that the person who installs Fenrarr has to fix. Shown without a stack trace.</summary>
public sealed class StartupException(string message) : Exception(message);

/// <summary>What a container without a shell cannot do in an entry script.</summary>
public static class ContainerSetup
{
    public const string UmaskVariable = "UMASK";
    public const string DefaultUmask = "002";

    private const int CanRead = 4;
    private const int CanWrite = 2;
    private const int CanEnter = 1;

    /// <summary>Reads an octal value such as 002 or 0022. Unraid passes empty variables, which mean the default.</summary>
    public static UnixFileMode ParseUmask(string? value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? DefaultUmask : value.Trim();
        if (text.Length is < 3 or > 4 || text.Any(c => c is < '0' or > '7') || (text.Length == 4 && text[0] != '0'))
        {
            throw new StartupException($"{UmaskVariable} must be an octal number such as 002 or 022, not '{text}'.");
        }

        return (UnixFileMode)Convert.ToInt32(text, 8);
    }

    /// <summary>True only for a clear yes, so that an empty variable means no.</summary>
    public static bool IsYes(string? value) => value?.Trim().ToLowerInvariant() is "true" or "1" or "yes";

    public static void ApplyUmask(UnixFileMode mask)
    {
        if (!OperatingSystem.IsWindows())
        {
            _ = umask((uint)mask);
        }
    }

    /// <returns>A warning, or null.</returns>
    /// <exception cref="StartupException">Fenrarr cannot run like this.</exception>
    public static string? CheckFolders(FenrarrOptions options)
    {
        try
        {
            Directory.CreateDirectory(options.ConfigPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw NotAccessible("configuration", options.ConfigPath);
        }

        if (!IsAccessible(options.ConfigPath, CanRead | CanWrite | CanEnter))
        {
            throw NotAccessible("configuration", options.ConfigPath);
        }

        if (!Directory.Exists(options.DataPath))
        {
            throw new StartupException($"The data folder '{options.DataPath}' does not exist. Map the parent of your download folders to it.");
        }

        if (!IsAccessible(options.DataPath, CanRead | CanEnter))
        {
            throw NotAccessible("data", options.DataPath);
        }

        // The folders below it may still be writable, so this alone is no reason to stop.
        return IsAccessible(options.DataPath, CanWrite) ? null
            : $"{Who()} cannot write to '{options.DataPath}' itself. Extraction works only in folders below it that are writable.";
    }

    private static StartupException NotAccessible(string name, string path) => new(
        $"{Who()} cannot read and write the {name} folder '{path}'. On the host, give the mapped folder to that user, for example with: chown 99:100 <folder>");

    private static string Who() => OperatingSystem.IsWindows() ? "This user" : $"User {geteuid()}:{getegid()}";

    private static bool IsAccessible(string path, int mode) => OperatingSystem.IsWindows() || access(path, mode) == 0;

#pragma warning disable IDE1006 // Native names.
    [DllImport("libc")]
    private static extern uint umask(uint mask);

    [DllImport("libc")]
    private static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport("libc")]
    private static extern uint geteuid();

    [DllImport("libc")]
    private static extern uint getegid();
#pragma warning restore IDE1006
}
