namespace Fenrarr.Core;

/// <summary>Limits applied to what is actually written, never to what archive headers claim.</summary>
public sealed record ExtractionLimits
{
    private const long MiB = 1024 * 1024;
    private const long GiB = 1024 * MiB;

    public long MaxTotalBytes { get; init; } = 500 * GiB;

    public int MaxEntries { get; init; } = 100_000;

    /// <summary>Highest allowed extracted size divided by the size of the archive on disk.</summary>
    public double MaxExpansionRatio { get; init; } = 200;

    /// <summary>The ratio is ignored below this size, so small and very compressible archives still work.</summary>
    public long ExpansionRatioThresholdBytes { get; init; } = 100 * MiB;

    /// <summary>Free space that must remain on the output volume.</summary>
    public long FreeSpaceReserveBytes { get; init; } = 10 * GiB;
}
