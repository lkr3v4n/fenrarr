namespace Fenrarr.Core;

public enum ExtractionStatus
{
    Success,
    MissingVolume,
    WrongPassword,
    Corrupt,
    UnsafeEntry,
    LimitExceeded,
    Unsupported,
    IoError,
}

public readonly record struct ExtractionProgress(long BytesWritten, long? TotalBytes);

/// <summary>A class rather than a record, so that no generated ToString can print the password.</summary>
public sealed class ExtractorRequest
{
    /// <summary>Full paths of every volume, first volume first.</summary>
    public required IReadOnlyList<string> VolumePaths { get; init; }

    public required ArchiveFormat Format { get; init; }

    /// <summary>Existing, empty directory that receives the content.</summary>
    public required string TargetDirectory { get; init; }

    public required ExtractionLimits Limits { get; init; }

    public string? Password { get; init; }

    public IProgress<ExtractionProgress>? Progress { get; init; }
}

/// <param name="IntegrityVerified">False when the content could not be checked against a checksum. Such an
/// archive must never be moved or deleted afterwards.</param>
public sealed record ExtractorResult(
    ExtractionStatus Status,
    string? Message = null,
    long BytesWritten = 0,
    int FilesWritten = 0,
    bool IntegrityVerified = false);

/// <summary>Unpacks one archive into a directory. Implementations must treat the archive as hostile, may leave
/// partial content behind on failure, and must throw only for cancellation.</summary>
public interface IExtractor
{
    Task<ExtractorResult> ExtractAsync(ExtractorRequest request, CancellationToken cancellationToken);
}
