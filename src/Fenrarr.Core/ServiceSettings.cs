namespace Fenrarr.Core;

/// <summary>Settings for the whole service, stored as a single row.</summary>
public sealed class ServiceSettings
{
    public int Id { get; set; } = 1;

    public int GlobalConcurrency { get; set; } = 2;

    public TimeSpan StabilityPeriod { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan RescanInterval { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan MissingVolumeTimeout { get; set; } = TimeSpan.FromHours(24);

    public long MaxTotalBytes { get; set; } = new ExtractionLimits().MaxTotalBytes;

    public int MaxEntries { get; set; } = new ExtractionLimits().MaxEntries;

    public double MaxExpansionRatio { get; set; } = new ExtractionLimits().MaxExpansionRatio;

    public long FreeSpaceReserveBytes { get; set; } = new ExtractionLimits().FreeSpaceReserveBytes;

    public int LogRetentionDays { get; set; } = 14;

    /// <summary>Zero keeps history forever.</summary>
    public int HistoryRetentionDays { get; set; } = 90;

    public ExtractionLimits ToLimits() => new()
    {
        MaxTotalBytes = MaxTotalBytes,
        MaxEntries = MaxEntries,
        MaxExpansionRatio = MaxExpansionRatio,
        FreeSpaceReserveBytes = FreeSpaceReserveBytes,
    };

    /// <returns>The first problem found, or null.</returns>
    public string? Validate() => this switch
    {
        { GlobalConcurrency: < 1 } => "The global concurrency limit must be at least 1.",
        _ when StabilityPeriod < TimeSpan.FromSeconds(1) => "The stability period must be at least 1 second.",
        _ when RescanInterval < TimeSpan.FromSeconds(1) => "The rescan interval must be at least 1 second.",
        _ when MissingVolumeTimeout <= TimeSpan.Zero => "The missing volume timeout must be positive.",
        { MaxTotalBytes: < 1 } or { MaxEntries: < 1 } or { MaxExpansionRatio: < 1 } => "The extraction limits must be at least 1.",
        { FreeSpaceReserveBytes: < 0 } => "The free space reserve cannot be negative.",
        { LogRetentionDays: < 1 } => "Logs must be kept for at least 1 day.",
        { HistoryRetentionDays: < 0 } => "History retention cannot be negative.",
        _ => null,
    };
}
