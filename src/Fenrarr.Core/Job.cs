namespace Fenrarr.Core;

public enum JobState
{
    /// <summary>Found, but the files are still changing.</summary>
    Pending,
    WaitingForVolumes,
    Queued,
    Extracting,
    Completed,
    Failed,
    Cancelled,
}

public enum CancelReason
{
    None,
    User,

    /// <summary>The archive was there before the folder was watched.</summary>
    AlreadyPresent,

    /// <summary>The files disappeared. If they come back, for example after a remount, they are processed.</summary>
    Removed,
}

public enum JobEventLevel
{
    Information,
    Warning,
    Error,
}

public sealed class Job
{
    /// <summary>Ascending, so it is also the queue order.</summary>
    public long Id { get; set; }

    public int? FolderId { get; set; }

    public WatchedFolder? Folder { get; set; }

    public string Directory { get; set; } = "";

    /// <summary>Identifies the archive set within its directory, whichever volumes are present.</summary>
    public string SetKey { get; set; } = "";

    public string Name { get; set; } = "";

    public ArchiveFormat Format { get; set; }

    public string Fingerprint { get; set; } = "";

    public JobState State { get; set; }

    public CancelReason CancelReason { get; set; }

    /// <summary>Set when a user cancels a set that is still arriving, so that the next change does not restart it.</summary>
    public bool HoldSet { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime StateChangedUtc { get; set; }

    public string? Message { get; set; }

    public bool HasWarning { get; set; }

    public ExtractionStatus? Result { get; set; }

    public string? OutputRoot { get; set; }

    /// <summary>Name of the staging folder.</summary>
    public Guid StagingId { get; set; } = Guid.NewGuid();

    /// <summary>True from before staging is created until it is known to be gone.</summary>
    public bool StagingMayExist { get; set; }

    public string? Destination { get; set; }

    public long BytesWritten { get; set; }

    public int FilesWritten { get; set; }

    public bool IntegrityVerified { get; set; }

    /// <summary>False once the archive has left the disk, or a newer job covers it. Until then the job must be kept,
    /// because it is what stops the archive from being extracted again.</summary>
    public bool ArchivePresent { get; set; } = true;

    /// <summary>Set only once the content is verified and in place.</summary>
    public bool PostActionPending { get; set; }

    public List<JobVolume> Volumes { get; set; } = [];

    public List<JobEvent> Events { get; set; } = [];

    public List<Placement> Placements { get; set; } = [];

    public static bool IsActive(JobState state) =>
        state is JobState.Pending or JobState.WaitingForVolumes or JobState.Queued or JobState.Extracting;

    public static bool CanChange(JobState from, JobState to) => (from, to) switch
    {
        (JobState.Pending, JobState.WaitingForVolumes or JobState.Queued or JobState.Failed or JobState.Cancelled) => true,
        (JobState.WaitingForVolumes, JobState.Pending or JobState.Failed or JobState.Cancelled) => true,
        (JobState.Queued, JobState.Pending or JobState.Extracting or JobState.Cancelled) => true,
        (JobState.Extracting, not (JobState.Pending or JobState.Extracting)) => true,
        (JobState.Completed or JobState.Failed or JobState.Cancelled, JobState.Pending) => true,
        _ => false,
    };

    public void ChangeState(JobState to, DateTime nowUtc, string message, JobEventLevel level = JobEventLevel.Information)
    {
        if (!CanChange(State, to))
        {
            throw new InvalidOperationException($"Job {Id} cannot go from {State} to {to}.");
        }

        State = to;
        StateChangedUtc = nowUtc;
        Message = message;
        AddEvent(nowUtc, message, level);
    }

    public void AddEvent(DateTime nowUtc, string message, JobEventLevel level = JobEventLevel.Information)
    {
        HasWarning |= level == JobEventLevel.Warning;
        Events.Add(new JobEvent { AtUtc = nowUtc, Message = message, Level = level });
    }
}

public sealed class JobVolume
{
    public long Id { get; set; }

    public long JobId { get; set; }

    public int Index { get; set; }

    public string FileName { get; set; } = "";

    public long Size { get; set; }

    public long ModifiedTicks { get; set; }
}

public sealed class JobEvent
{
    public long Id { get; set; }

    public long JobId { get; set; }

    public DateTime AtUtc { get; set; }

    public JobEventLevel Level { get; set; }

    public string Message { get; set; } = "";
}

/// <summary>One intended move out of staging, saved before it is made so that a crash can be finished.</summary>
public sealed class Placement
{
    public long Id { get; set; }

    public long JobId { get; set; }

    public string Source { get; set; } = "";

    public string Destination { get; set; } = "";
}

/// <summary>An archive that Fenrarr itself extracted. The scanner ignores it while it is unchanged.</summary>
public sealed class ProducedArchive
{
    public long Id { get; set; }

    public long JobId { get; set; }

    public string Path { get; set; } = "";

    public long Size { get; set; }

    public long ModifiedTicks { get; set; }
}
