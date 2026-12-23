using System.IO.Hashing;
using Fenrarr.Core;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Readers;

namespace Fenrarr.Infrastructure;

/// <summary>Extracts zip and rar archives with SharpCompress, writing every file itself.</summary>
/// <param name="getFreeSpace">Returns the free bytes on the volume that holds a path.</param>
public sealed class SharpCompressExtractor(Func<string, long>? getFreeSpace = null) : IExtractor
{
    private const int BufferSize = 128 * 1024;
    private const long FreeSpaceCheckInterval = 64 * 1024 * 1024;

    /// <summary>
    /// The largest that fits in one array. SharpCompress allows only 64 MiB unless told otherwise, but WinRAR offers up
    /// to 1 GiB. A tiny hostile archive can ask for this much too, which is why the container has a memory limit.
    /// </summary>
    private const long MaxRar5Dictionary = 1024L * 1024 * 1024;

    static SharpCompressExtractor() => DictionarySizeLimits.Rar5 = MaxRar5Dictionary;

    private readonly Func<string, long> _getFreeSpace = getFreeSpace ?? (path => new DriveInfo(path).AvailableFreeSpace);

    public Task<ExtractorResult> ExtractAsync(ExtractorRequest request, CancellationToken cancellationToken) =>
        Task.Run(() => Extract(request, cancellationToken), cancellationToken);

    private ExtractorResult Extract(ExtractorRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return new Job(request, _getFreeSpace, cancellationToken).Run();
        }
        catch (StopException stop)
        {
            return new(stop.Status, stop.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Library messages are never passed on: only the type name, so nothing sensitive can leak.
            var (status, text) = Classify(ex);
            return new(status, $"{text} ({ex.GetType().Name})");
        }
    }

    private static (ExtractionStatus Status, string Text) Classify(Exception ex) => ex switch
    {
        SharpCompress.Common.CryptographicException => (ExtractionStatus.WrongPassword, "The password is missing or wrong"),
        IncompleteArchiveException or MultiVolumeExtractionException or MultipartStreamRequiredException =>
            (ExtractionStatus.MissingVolume, "The archive is incomplete"),
        // The library has no separate type for this. A test fails if its wording changes.
        InvalidFormatException when ex.Message.Contains("dictionary size", StringComparison.Ordinal)
            || ex.Message.Contains("window size", StringComparison.Ordinal) =>
            (ExtractionStatus.Unsupported, "The archive needs a larger dictionary than Fenrarr supports"),
        OutOfMemoryException => (ExtractionStatus.LimitExceeded, "The archive needs too much memory"),
        EndOfStreamException => (ExtractionStatus.Corrupt, "The archive is truncated"),
        IOException or UnauthorizedAccessException => (ExtractionStatus.IoError, "Reading or writing failed"),
        _ => (ExtractionStatus.Corrupt, "The archive is corrupt"),
    };

    private sealed class StopException(ExtractionStatus status, string message) : Exception(message)
    {
        public ExtractionStatus Status { get; } = status;
    }

    private sealed record PlannedEntry(
        string? Key, string RelativePath, bool IsDirectory, bool IsEncrypted, long? Size, uint? ExpectedCrc, DateTime? Modified);

    private sealed class Job(ExtractorRequest request, Func<string, long> getFreeSpace, CancellationToken cancellationToken)
    {
        private readonly byte[] _buffer = new byte[BufferSize];
        private readonly bool _isRar5 = request.Format == ArchiveFormat.Rar && RarVolumeInspector.IsRar5(request.VolumePaths[0]);
        private readonly ExtractionBudget _budget = request.Budget;
        private readonly long _startBytes = request.Budget.BytesWritten;
        private long _nextSpaceCheck;
        private int _files;
        private long? _expectedTotal;

        public ExtractorResult Run()
        {
            if (request.Format == ArchiveFormat.Rar && RarVolumeInspector.SaysAnotherVolumeFollows(request.VolumePaths[^1]))
            {
                throw new StopException(ExtractionStatus.MissingVolume, "The last volume is missing.");
            }

            var volumes = request.VolumePaths.Select(p => new FileInfo(p)).ToList();
            var options = new ReaderOptions { Password = request.Password };
            using IArchive archive = request.Format == ArchiveFormat.Rar
                ? RarArchive.OpenArchive(volumes, options)
                : ZipArchive.OpenArchive(volumes, options);

            // Every entry is checked before the first byte is written.
            var plan = MakePlanCheckingPassword(archive);
            _expectedTotal = _startBytes + TotalSize(plan);
            CheckFreeSpace();

            if (archive.IsSolid)
            {
                ExtractSolid(archive, plan);
            }
            else
            {
                foreach (var (entry, planned) in archive.Entries.Zip(plan))
                {
                    Write(planned, entry.OpenEntryStream);
                }
            }

            // SharpCompress skips checksums for encrypted RAR entries, and RAR5 normally stores a keyed checksum
            // that cannot be compared from outside the library. RAR4 is compared in Write.
            var verified = !(_isRar5 && plan.Any(e => e is { IsEncrypted: true, IsDirectory: false }));
            return new(ExtractionStatus.Success, null, _budget.BytesWritten - _startBytes, _files, verified);
        }

        private List<PlannedEntry> MakePlanCheckingPassword(IArchive archive)
        {
            try
            {
                return MakePlan(archive);
            }
            catch (Exception ex) when (request.Format == ArchiveFormat.Rar && IsCorrupt(ex) && RarVolumeInspector.HasEncryptedRar4Headers(request.VolumePaths[0]))
            {
                throw WrongPasswordOrCorrupt();
            }
        }

        private List<PlannedEntry> MakePlan(IArchive archive)
        {
            var plan = new List<PlannedEntry>();
            var filePaths = new HashSet<string>(PathRules.Comparer);

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_budget.Entries >= _budget.Limits.MaxEntries)
                {
                    throw new StopException(ExtractionStatus.LimitExceeded, $"The archive has more than {_budget.Limits.MaxEntries} entries.");
                }

                var planned = Plan(entry);
                if (!planned.IsDirectory && !filePaths.Add(planned.RelativePath))
                {
                    throw Unsafe(entry.Key, "the same path appears twice");
                }

                plan.Add(planned);
                _budget.Entries++;
            }

            return plan.Count > 0 ? plan : throw new StopException(ExtractionStatus.Corrupt, "The archive has no readable entries.");
        }

        private PlannedEntry Plan(IArchiveEntry entry)
        {
            if (!entry.IsComplete)
            {
                throw new StopException(ExtractionStatus.MissingVolume, "A volume is missing.");
            }

            RejectSpecialEntry(entry);

            if (!EntryPathValidator.TryResolve(request.TargetDirectory, entry.Key, out var path, out var error))
            {
                throw Unsafe(entry.Key, error!);
            }

            if (path.Length == 0 && !entry.IsDirectory)
            {
                throw Unsafe(entry.Key, "empty name");
            }

            if (entry.IsEncrypted && request.Password is null)
            {
                throw new StopException(ExtractionStatus.WrongPassword, "The archive needs a password.");
            }

            var size = entry.IsDirectory || entry.Size == long.MaxValue ? (long?)null : entry.Size;
            if (size < 0)
            {
                throw new StopException(ExtractionStatus.Corrupt, "An entry has a negative size.");
            }

            return new(entry.Key, path, entry.IsDirectory, entry.IsEncrypted, size, ExpectedCrc(entry), entry.LastModifiedTime);
        }

        private uint? ExpectedCrc(IArchiveEntry entry)
        {
            if (entry.IsDirectory)
            {
                return null;
            }

            if (request.Format == ArchiveFormat.Zip)
            {
                // WinZip AES (AE-2) stores a zero CRC. SharpCompress checks its authentication code instead.
                return entry.IsEncrypted && entry.Crc == 0 ? null : (uint)entry.Crc;
            }

            return entry.IsEncrypted && !_isRar5 ? (uint)entry.Crc : null;
        }

        private static void RejectSpecialEntry(IArchiveEntry entry)
        {
            const int typeMask = 0xF000;
            const int symlink = 0xA000;

            if (entry is RarEntry rar)
            {
                // Covers symlinks, junctions, hardlinks and "file copy" references in RAR5.
                if (rar.IsRedir || (rar.Attrib & typeMask) == symlink)
                {
                    throw Unsafe(entry.Key, "links are not allowed");
                }

                return;
            }

            // Zip keeps the Unix mode in the high half: only regular files, directories and "not set" are accepted.
            if (((entry.Attrib ?? 0) >> 16 & typeMask) is not (0 or 0x8000 or 0x4000))
            {
                throw Unsafe(entry.Key, "links and special files are not allowed");
            }
        }

        private void ExtractSolid(IArchive archive, List<PlannedEntry> plan)
        {
            using var reader = archive.ExtractAllEntries();
            foreach (var planned in plan)
            {
                // The reader parses the headers again, so make sure that it sees what was checked.
                if (!reader.MoveToNextEntry() || reader.Entry.Key != planned.Key || reader.Entry.IsDirectory != planned.IsDirectory)
                {
                    throw new StopException(ExtractionStatus.Corrupt, "The archive headers are inconsistent.");
                }

                Write(planned, reader.OpenEntryStream);
            }
        }

        private void Write(PlannedEntry entry, Func<Stream> open)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = Path.Combine(request.TargetDirectory, entry.RelativePath);
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(destination);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0))
            {
                try
                {
                    Copy(entry, open, output);
                }
                catch (Exception ex) when (entry.IsEncrypted && !_isRar5 && IsCorrupt(ex))
                {
                    throw WrongPasswordOrCorrupt();
                }

                // The original may be deleted later, and a restart may trust what is in staging, so this must
                // survive a power cut.
                output.Flush(flushToDisk: true);
            }

            _files++;
            if (entry.Modified is { } modified)
            {
                SetModifiedTime(destination, modified);
            }
        }

        private static bool IsCorrupt(Exception ex) =>
            ex is not OperationCanceledException
            && (ex is StopException stop ? stop.Status : Classify(ex).Status) == ExtractionStatus.Corrupt;

        /// <summary>Without a reliable password check, a wrong password looks exactly like damaged data.</summary>
        private static StopException WrongPasswordOrCorrupt() =>
            new(ExtractionStatus.WrongPassword, "The password is wrong or the archive is corrupt.");

        private void Copy(PlannedEntry entry, Func<Stream> open, FileStream output)
        {
            var crc = new Crc32();
            long size = 0;

            // Disposing can also verify, so it must happen before the entry counts as good.
            using (var input = open())
            {
                int read;
                while ((read = input.Read(_buffer, 0, _buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    size += read;
                    if (size > entry.Size)
                    {
                        throw new StopException(ExtractionStatus.Corrupt, "An entry is larger than its header says.");
                    }

                    CheckLimits(read);
                    crc.Append(_buffer.AsSpan(0, read));
                    output.Write(_buffer, 0, read);
                    _budget.BytesWritten += read;
                    request.Progress?.Report(new(_budget.BytesWritten, _expectedTotal));
                }
            }

            if (entry.Size is { } expected && size != expected)
            {
                throw new StopException(ExtractionStatus.Corrupt, "An entry is smaller than its header says.");
            }

            if (entry.ExpectedCrc is { } expectedCrc && crc.GetCurrentHashAsUInt32() != expectedCrc)
            {
                throw new StopException(ExtractionStatus.Corrupt, "A checksum does not match.");
            }
        }

        /// <summary>Called before each write, so a limit is never passed even by one buffer.</summary>
        private void CheckLimits(int next)
        {
            var limits = _budget.Limits;
            var total = _budget.BytesWritten + next;
            if (total > limits.MaxTotalBytes)
            {
                throw new StopException(ExtractionStatus.LimitExceeded, $"The archive extracts to more than {limits.MaxTotalBytes} bytes.");
            }

            if (total > limits.ExpansionRatioThresholdBytes && total > _budget.ArchiveBytes * limits.MaxExpansionRatio)
            {
                throw new StopException(ExtractionStatus.LimitExceeded, $"The archive expands more than {limits.MaxExpansionRatio}:1.");
            }

            if (total >= _nextSpaceCheck)
            {
                CheckFreeSpace();
            }
        }

        private void CheckFreeSpace()
        {
            var spare = getFreeSpace(request.TargetDirectory) - _budget.Limits.FreeSpaceReserveBytes;
            if (spare < BufferSize)
            {
                throw new StopException(ExtractionStatus.LimitExceeded, "Not enough free space.");
            }

            // Look again sooner when space is short, so the reserve holds between checks.
            _nextSpaceCheck = _budget.BytesWritten + Math.Min(FreeSpaceCheckInterval, spare / 2);
        }

        private static long? TotalSize(List<PlannedEntry> plan)
        {
            long total = 0;
            foreach (var entry in plan.Where(e => !e.IsDirectory))
            {
                if (entry.Size is not { } size || size > long.MaxValue - total)
                {
                    return null;
                }

                total += size;
            }

            return total;
        }

        private static void SetModifiedTime(string path, DateTime modified)
        {
            try
            {
                File.SetLastWriteTime(path, modified);
            }
            catch (ArgumentOutOfRangeException)
            {
                // A nonsense date in the archive is not a reason to fail.
            }
        }

        private static StopException Unsafe(string? key, string reason) =>
            new(ExtractionStatus.UnsafeEntry, $"Unsafe entry '{SafeText.Printable(key)}': {reason}.");
    }
}
