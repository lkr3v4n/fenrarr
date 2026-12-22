using System.Runtime.InteropServices;

namespace Fenrarr.Infrastructure;

public sealed class DifferentMountException(string source, string destination)
    : IOException($"'{source}' and '{destination}' are on different mounts. Fenrarr does not copy between mounts.");

/// <summary>
/// Moves by renaming only. <see cref="File.Move(string, string)"/> is unsuitable because it silently copies when
/// the paths are on different mounts.
/// </summary>
public static class AtomicMove
{
    private const int AtCurrentDirectory = -100;
    private const uint RenameNoReplace = 1;

    private const int ErrorExists = 17;
    private const int ErrorCrossDevice = 18;
    private const int ErrorInvalid = 22;
    private const int ErrorNotImplemented = 38;
    private const int ErrorNotEmpty = 39;
    private const int ErrorNotSupported = 95;

    /// <returns>False when the destination already exists. It is never replaced.</returns>
    public static bool TryMove(string source, string destination)
    {
        if (Path.Exists(destination))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            MoveOnWindows(source, destination);
            return true;
        }

        var error = Rename(source, destination, noReplace: true);
        if (error is ErrorInvalid or ErrorNotImplemented or ErrorNotSupported)
        {
            // Some FUSE file systems do not support the no-replace flag; the check above then has to do.
            error = Rename(source, destination, noReplace: false);
        }

        return error switch
        {
            0 => true,
            ErrorExists or ErrorNotEmpty => false,
            ErrorCrossDevice => throw new DifferentMountException(source, destination),
            _ => throw new IOException($"Could not move '{source}' to '{destination}': {Marshal.GetPInvokeErrorMessage(error)}"),
        };
    }

    private static void MoveOnWindows(string source, string destination)
    {
        if (!string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase))
        {
            throw new DifferentMountException(source, destination);
        }

        if (Directory.Exists(source))
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination);
        }
    }

    private static int Rename(string source, string destination, bool noReplace)
    {
        var result = noReplace
            ? renameat2(AtCurrentDirectory, source, AtCurrentDirectory, destination, RenameNoReplace)
            : rename(source, destination);
        return result == 0 ? 0 : Marshal.GetLastPInvokeError();
    }

#pragma warning disable IDE1006 // Native names.
    [DllImport("libc", SetLastError = true)]
    private static extern int renameat2(
        int oldDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        int newDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int rename(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);
#pragma warning restore IDE1006
}
