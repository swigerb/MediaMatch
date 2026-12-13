namespace MediaMatch.CLI.Infrastructure;

/// <summary>Resolves isolated paths used by the production CLI entry point.</summary>
internal sealed class CliPaths
{
    /// <summary>The environment variable that overrides the settings directory.</summary>
    internal const string SettingsDirectoryVariable = "MEDIAMATCH_SETTINGS_DIR";

    /// <summary>The environment variable that overrides the log directory.</summary>
    internal const string LogDirectoryVariable = "MEDIAMATCH_LOG_DIR";

    /// <summary>Initializes paths for this process.</summary>
    public CliPaths()
    {
        var defaultDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaMatch");

        SettingsDirectory = Path.GetFullPath(
            Environment.GetEnvironmentVariable(SettingsDirectoryVariable) ?? defaultDirectory);
        LogDirectory = Path.GetFullPath(
            Environment.GetEnvironmentVariable(LogDirectoryVariable) ??
            Path.Combine(defaultDirectory, "logs"));
    }

    internal CliPaths(string settingsDirectory, string logDirectory)
    {
        SettingsDirectory = Path.GetFullPath(settingsDirectory);
        LogDirectory = Path.GetFullPath(logDirectory);
    }

    /// <summary>Gets the profile directory containing settings, undo history, and metadata cache.</summary>
    public string SettingsDirectory { get; }

    /// <summary>Gets the directory containing rolling CLI logs.</summary>
    public string LogDirectory { get; }

    /// <summary>Gets the legacy plaintext CLI configuration path.</summary>
    public string LegacyConfigurationPath => Path.Combine(SettingsDirectory, "config.json");
}
