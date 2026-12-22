namespace Fenrarr.Core;

/// <summary>Checks folder settings. Every path must already be a full path with links resolved.</summary>
public static class FolderRules
{
    public const int MaxNestedDepth = 3;

    /// <returns>The first problem found, or null.</returns>
    public static string? Validate(WatchedFolder folder, IEnumerable<WatchedFolder> others, string dataRoot)
    {
        var watched = others.Where(o => o.Id != folder.Id).ToList();
        if (!PathRules.IsInside(dataRoot, folder.Path))
        {
            return "The watched folder is outside the data root.";
        }

        if (watched.Any(o => PathRules.IsInside(o.Path, folder.Path) || PathRules.IsInside(folder.Path, o.Path)))
        {
            return "The folder overlaps another watched folder.";
        }

        if (folder.ConcurrencyLimit < 1)
        {
            return "The concurrency limit must be at least 1.";
        }

        if (folder.NestedDepth is < 0 or > MaxNestedDepth)
        {
            return $"Nested depth must be between 0 and {MaxNestedDepth}.";
        }

        if (folder.OutputLocation == OutputLocation.ChosenDirectory)
        {
            if (string.IsNullOrEmpty(folder.OutputDirectory))
            {
                return "Choose an output directory.";
            }

            if (!PathRules.IsInside(dataRoot, folder.OutputDirectory))
            {
                return "The output directory is outside the data root.";
            }
        }

        if (folder.PostAction == PostAction.Move)
        {
            if (string.IsNullOrEmpty(folder.MoveToDirectory))
            {
                return "Choose a folder to move archives to.";
            }

            if (!PathRules.IsInside(dataRoot, folder.MoveToDirectory))
            {
                return "The folder to move archives to is outside the data root.";
            }

            // Otherwise a moved archive would be found and extracted again.
            if (watched.Append(folder).Any(o => PathRules.IsInside(o.Path, folder.MoveToDirectory)))
            {
                return "The folder to move archives to is inside a watched folder.";
            }
        }

        // The same loop could be created from the other side, by watching a folder that archives are moved to.
        return watched.Any(o => o.PostAction == PostAction.Move && o.MoveToDirectory is { } target && PathRules.IsInside(folder.Path, target))
            ? "Another folder moves its archives into this one."
            : null;
    }
}
