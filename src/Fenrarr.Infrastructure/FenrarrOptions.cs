namespace Fenrarr.Infrastructure;

/// <summary>Deployment settings from the "Fenrarr" configuration section. Everything else is in the database.</summary>
public sealed class FenrarrOptions
{
    public string ConfigPath { get; set; } = "/config";

    /// <summary>Parent of every directory that Fenrarr may touch.</summary>
    public string DataPath { get; set; } = "/data";

    /// <summary>File events only make detection faster. Turning them off leaves the periodic rescan.</summary>
    public bool UseWatcher { get; set; } = true;

    public string DatabasePath => Path.Combine(ConfigPath, "fenrarr.db");

    public string KeysPath => Path.Combine(ConfigPath, "keys");

    public string LogsPath => Path.Combine(ConfigPath, "logs");
}
