namespace Fenrarr.Core;

/// <summary>The single login, stored as one row. There is no row until a password has been chosen.</summary>
public sealed class AdminAccount
{
    public int Id { get; set; } = 1;

    public string PasswordHash { get; set; } = "";

    /// <summary>Copied into each session. Changing it ends all of them.</summary>
    public string SecurityStamp { get; set; } = "";
}
