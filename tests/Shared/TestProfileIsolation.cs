using System.Runtime.CompilerServices;

namespace MediaMatch.Tests;

internal static class TestProfileIsolation
{
    internal const string SettingsDirectoryVariable = "MEDIAMATCH_SETTINGS_DIR";
    internal const string LogDirectoryVariable = "MEDIAMATCH_LOG_DIR";

    private static string? _ownedProfileDirectory;

    [ModuleInitializer]
#pragma warning disable CA2255
    internal static void Initialize()
#pragma warning restore CA2255
    {
        ValidateCurrentEnvironment();

        var settingsDirectory = Environment.GetEnvironmentVariable(SettingsDirectoryVariable);
        var logDirectory = Environment.GetEnvironmentVariable(LogDirectoryVariable);

        if (!string.IsNullOrWhiteSpace(settingsDirectory) &&
            !string.IsNullOrWhiteSpace(logDirectory))
        {
            return;
        }

        _ownedProfileDirectory = Path.Combine(
            Path.GetTempPath(),
            $"MediaMatch-tests-{Environment.ProcessId}-{Guid.NewGuid():N}");
        if (string.IsNullOrWhiteSpace(settingsDirectory))
        {
            Environment.SetEnvironmentVariable(
                SettingsDirectoryVariable,
                Path.Combine(_ownedProfileDirectory, "settings"));
        }

        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            Environment.SetEnvironmentVariable(
                LogDirectoryVariable,
                Path.Combine(_ownedProfileDirectory, "logs"));
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => DeleteOwnedProfile();
    }

    internal static void ValidateCurrentEnvironment()
    {
        var settingsDirectory = Environment.GetEnvironmentVariable(SettingsDirectoryVariable);
        var logDirectory = Environment.GetEnvironmentVariable(LogDirectoryVariable);
        foreach (var realProfileDirectory in GetRealProfileDirectories())
        {
            ValidateConfiguredPath(
                SettingsDirectoryVariable,
                settingsDirectory,
                realProfileDirectory);
            ValidateConfiguredPath(
                LogDirectoryVariable,
                logDirectory,
                realProfileDirectory);
        }
    }

    internal static string GetMacOsProfileDirectory(string userProfile) =>
        Path.Combine(
            userProfile,
            "Library",
            "Application Support",
            "MediaMatch");

    internal static string GetXdgProfileDirectory(
        string userProfile,
        string? xdgConfigHome) =>
        !string.IsNullOrWhiteSpace(xdgConfigHome)
            ? Path.Combine(xdgConfigHome, "MediaMatch")
            : Path.Combine(userProfile, ".config", "MediaMatch");

    internal static string[] GetRealProfileDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            var directories = new List<string>();
            var localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
                directories.Add(Path.Combine(localAppData, "MediaMatch"));
            var environmentLocalAppData =
                Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrWhiteSpace(environmentLocalAppData))
                directories.Add(Path.Combine(environmentLocalAppData, "MediaMatch"));
            return directories.Distinct(
                    OperatingSystem.IsWindows()
                        ? StringComparer.OrdinalIgnoreCase
                        : StringComparer.Ordinal)
                .ToArray();
        }

        var userProfile = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return [GetMacOsProfileDirectory(userProfile)];

        var xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var defaultConfig = GetXdgProfileDirectory(userProfile, xdgConfig);
        return [defaultConfig];
    }

    internal static void ValidateConfiguredPath(
        string variableName,
        string? configuredPath,
        string realProfileDirectory)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return;

        var configuredFullPath = ResolveLinkTarget(configuredPath);
        var realFullPath = ResolveLinkTarget(realProfileDirectory);
        if (PathsOverlap(configuredFullPath, realFullPath))
        {
            throw new InvalidOperationException(
                $"{variableName} resolves to '{configuredFullPath}', which overlaps the " +
                $"real MediaMatch profile '{realFullPath}'. Tests must use an isolated temp path.");
        }
    }

    internal static string ResolveLinkTarget(string path)
    {
        var fullPath = NormalizePath(path);
        var suffix = new List<string>();
        var probe = fullPath;
        while (!Directory.Exists(probe) && !File.Exists(probe))
        {
            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent))
                break;
            suffix.Insert(0, Path.GetFileName(probe));
            probe = parent;
        }

        if (Directory.Exists(probe))
        {
            var resolved = new DirectoryInfo(probe).ResolveLinkTarget(true);
            if (resolved is not null)
                probe = resolved.FullName;
        }
        else if (File.Exists(probe))
        {
            var resolved = new FileInfo(probe).ResolveLinkTarget(true);
            if (resolved is not null)
                probe = resolved.FullName;
        }

        foreach (var segment in suffix)
            probe = Path.Combine(probe, segment);
        return NormalizePath(probe);
    }

    internal static bool PathsOverlap(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return PathsEqual(left, right, comparison) ||
            IsDescendant(left, right, comparison) ||
            IsDescendant(right, left, comparison);
    }

    private static void DeleteOwnedProfile()
    {
        if (_ownedProfileDirectory is null ||
            !Directory.Exists(_ownedProfileDirectory))
        {
            return;
        }

        Directory.Delete(_ownedProfileDirectory, recursive: true);
    }

    private static string NormalizePath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool PathsEqual(
        string left,
        string right,
        StringComparison comparison) =>
        string.Equals(left, right, comparison);

    private static bool IsDescendant(
        string path,
        string possibleAncestor,
        StringComparison comparison) =>
        path.StartsWith(
            possibleAncestor + Path.DirectorySeparatorChar,
            comparison);
}
