using Fenrarr.Core;

namespace Fenrarr.Infrastructure.Files;

/// <summary>Moves or deletes the volumes of an archive whose content is verified and in place.</summary>
public sealed class PostActionRunner(DataRoot dataRoot)
{
    /// <param name="resuming">True after a restart, when some volumes may already have been handled.</param>
    /// <returns>Null on success, otherwise why the archive was left alone.</returns>
    public string? Run(PostAction action, string directory, IReadOnlyList<JobVolume> volumes, string? moveTo, bool resuming)
    {
        try
        {
            if (!dataRoot.Contains(directory))
            {
                return "its folder now leads outside the data root";
            }

            var present = new List<string>();
            foreach (var volume in volumes)
            {
                var path = Path.Combine(directory, volume.FileName);
                var file = FolderListing.TryRead(new FileInfo(path));
                if (file is null && resuming)
                {
                    continue;
                }

                if (file is null || file.Size != volume.Size || file.ModifiedTicks != volume.ModifiedTicks)
                {
                    return "its files have changed since it was queued";
                }

                present.Add(path);
            }

            switch (action)
            {
                case PostAction.Delete:
                    present.ForEach(File.Delete);
                    return null;
                case PostAction.Move:
                    return Move(present, moveTo);
                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private string? Move(List<string> files, string? moveTo)
    {
        if (moveTo is null || !Directory.Exists(moveTo))
        {
            return "the folder to move it to does not exist";
        }

        if (!dataRoot.Contains(moveTo))
        {
            return "the folder to move it to leads outside the data root";
        }

        var plan = new PlacementPlan(moveTo, [.. files.Select(f => new PlannedMove(f, Path.Combine(moveTo, Path.GetFileName(f))))]);
        return !plan.Moves.Any(m => Path.Exists(m.Destination)) && ExtractionRunner.TryPlace(plan)
            ? null
            : "the target folder already has a file with that name";
    }
}
