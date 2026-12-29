namespace MediaMatch.Core.Paths;

/// <summary>Resolves profile directories used for MediaMatch user data.</summary>
public class MediaMatchPaths
{
    /// <summary>The environment variable that overrides the settings and data directory.</summary>
    public const string SettingsDirectoryVariable = "MEDIAMATCH_SETTINGS_DIR";

    /// <summary>The environment variable that overrides the log directory.</summary>
    public const string LogDirectoryVariable = "MEDIAMATCH_LOG_DIR";

    /// <summary>Initializes paths from the current process environment.</summary>
    public MediaMatchPaths()
        : this(Environment.GetEnvironmentVariable)
    {
    }

    /// <summary>Initializes paths with an environment-variable provider.</summary>
    /// <param name="getEnvironmentVariable">Provides environment variable values by name.</param>
    public MediaMatchPaths(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var defaultSettingsDirectory = GetDefaultSettingsDirectory();
        SettingsDirectory = ResolveDirectory(
            getEnvironmentVariable(SettingsDirectoryVariable),
            defaultSettingsDirectory);
        LogDirectory = ResolveDirectory(
            getEnvironmentVariable(LogDirectoryVariable),
            Path.Combine(defaultSettingsDirectory, "logs"));
    }

    /// <summary>Initializes paths with explicit directory values.</summary>
    public MediaMatchPaths(string settingsDirectory, string logDirectory)
    {
        SettingsDirectory = Path.GetFullPath(settingsDirectory);
        LogDirectory = Path.GetFullPath(logDirectory);
    }

    /// <summary>Gets the profile directory containing settings and other persistent data.</summary>
    public string SettingsDirectory { get; }

    /// <summary>Gets the directory containing rolling application logs.</summary>
    public string LogDirectory { get; }

    /// <summary>Gets the settings file path.</summary>
    public string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    /// <summary>Gets the persistent metadata cache directory.</summary>
    public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");

    /// <summary>Gets the local IMDb index directory.</summary>
    public string IndexDirectory => Path.Combine(SettingsDirectory, "index");

    /// <summary>Gets the protected credential file path.</summary>
    public string CredentialFilePath => Path.Combine(SettingsDirectory, "credentials.dat");

    /// <summary>Gets the undo journal path.</summary>
    public string UndoJournalPath => Path.Combine(SettingsDirectory, "undo.json");

    /// <summary>Gets the shell extension preset path.</summary>
    public string ShellPresetsPath => Path.Combine(SettingsDirectory, "shell-presets.json");

    /// <summary>Gets the Unix settings encryption key path.</summary>
    public string EncryptionKeyPath => Path.Combine(SettingsDirectory, ".encryption-key");

    /// <summary>Gets the legacy plaintext CLI configuration path.</summary>
    public string LegacyConfigurationPath => Path.Combine(SettingsDirectory, "config.json");

    /// <summary>
    /// Gets the directory for the File Explorer menu DLL. It's outside the install directory because
    /// File Explorer keeps the DLL loaded, which would block updates and uninstall.
    /// </summary>
    public static string ExplorerMenuDirectory => $"{GetDefaultSettingsDirectory()}.ExplorerMenu";

    /// <summary>
    /// Resolves the settings directory while preserving the platform service's
    /// historical platform-specific default.
    /// </summary>
    public static string ResolvePlatformSettingsDirectory()
    {
        if (OperatingSystem.IsWindows())
            return ResolveDirectory(
                Environment.GetEnvironmentVariable(SettingsDirectoryVariable),
                GetDefaultSettingsDirectory());

        if (OperatingSystem.IsMacOS())
        {
            return ResolveDirectory(
                Environment.GetEnvironmentVariable(SettingsDirectoryVariable),
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library",
                    "Application Support",
                    "MediaMatch"));
        }

        var xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var defaultDirectory = !string.IsNullOrEmpty(xdgConfig)
            ? Path.Combine(xdgConfig, "MediaMatch")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config",
                "MediaMatch");

        return ResolveDirectory(
            Environment.GetEnvironmentVariable(SettingsDirectoryVariable),
            defaultDirectory);
    }

    // Without DoNotVerify the result is empty, and so relative, until the folder has been created.
    private static string GetDefaultSettingsDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify),
            "MediaMatch");

    private static string ResolveDirectory(string? configured, string defaultDirectory) =>
        Path.GetFullPath(
            string.IsNullOrWhiteSpace(configured)
                ? defaultDirectory
                : configured);
}
