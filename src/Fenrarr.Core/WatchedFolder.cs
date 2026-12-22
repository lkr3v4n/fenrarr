namespace Fenrarr.Core;

public enum OutputLocation
{
    BesideArchive,
    ChosenDirectory,
}

public enum PostAction
{
    Keep,
    Move,
    Delete,
}

public sealed class WatchedFolder
{
    public int Id { get; set; }

    /// <summary>Full path with links resolved.</summary>
    public string Path { get; set; } = "";

    public bool Enabled { get; set; } = true;

    public bool Recursive { get; set; } = true;

    public OutputLocation OutputLocation { get; set; }

    public string? OutputDirectory { get; set; }

    public bool SubfolderPerArchive { get; set; } = true;

    public int ConcurrencyLimit { get; set; } = 1;

    public int NestedDepth { get; set; }

    public PostAction PostAction { get; set; }

    public string? MoveToDirectory { get; set; }

    /// <summary>False until the first scan has listed what was already there.</summary>
    public bool BaselineTaken { get; set; }

    public List<FolderPassword> ProtectedPasswords { get; set; } = [];
}

public sealed class FolderPassword
{
    public int Id { get; set; }

    public int FolderId { get; set; }

    public int Order { get; set; }

    /// <summary>Encrypted with Data Protection. Never plain text.</summary>
    public string ProtectedValue { get; set; } = "";
}
