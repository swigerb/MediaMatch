using System.Runtime.CompilerServices;

namespace MediaMatch.Tests;

internal static class TestProfileIsolation
{
    internal const string SettingsDirectoryVariable = "MEDIAMATCH_SETTINGS_DIR";
    internal const string LogDirectoryVariable = "MEDIAMATCH_LOG_DIR";

    private static string? _ownedProfileDirectory;
    private static bool _initialized;

    [ModuleInitializer]
#pragma warning disable CA2255
    internal static void Initialize()
#pragma warning restore CA2255
    {
        ValidateCurrentEnvironment();

        var settingsDirectory = Environment.GetEnvironmentVariable(SettingsDirectoryVariable);
        var logDirectory = Environment.GetEnvironmentVariable(LogDirectoryVariable);

        if (string.IsNullOrWhiteSpace(settingsDirectory))
        {
            _ownedProfileDirectory ??= Path.Combine(
                Path.GetTempPath(),
                $"MediaMatch-tests-{Environment.ProcessId}-{Guid.NewGuid():N}");
            Environment.SetEnvironmentVariable(
                SettingsDirectoryVariable,
                Path.Combine(_ownedProfileDirectory, "settings"));
        }

        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            _ownedProfileDirectory ??= Path.Combine(
                Path.GetTempPath(),
                $"MediaMatch-tests-{Environment.ProcessId}-{Guid.NewGuid():N}");
            Environment.SetEnvironmentVariable(
                LogDirectoryVariable,
                Path.Combine(_ownedProfileDirectory, "logs"));
        }

        if (_ownedProfileDirectory is not null)
            AppDomain.CurrentDomain.ProcessExit += (_, _) => DeleteOwnedProfile();
        _initialized = true;
    }

    internal static void ValidateCurrentEnvironment()
    {
        var settingsDirectory = Environment.GetEnvironmentVariable(SettingsDirectoryVariable);
        var logDirectory = Environment.GetEnvironmentVariable(LogDirectoryVariable);
        if (_initialized)
        {
            if (string.IsNullOrWhiteSpace(settingsDirectory))
            {
                throw new InvalidOperationException(
                    $"{SettingsDirectoryVariable} was cleared after test profile initialization.");
            }

            if (string.IsNullOrWhiteSpace(logDirectory))
            {
                throw new InvalidOperationException(
                    $"{LogDirectoryVariable} was cleared after test profile initialization.");
            }
        }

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

    internal static string[] GetRealProfileDirectories() =>
        GetRealProfileDirectories(
            OperatingSystem.IsWindows(),
            OperatingSystem.IsMacOS(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));

    internal static string[] GetRealProfileDirectories(
        bool isWindows,
        bool isMacOs,
        string userProfile,
        string? localApplicationData,
        string? environmentLocalApplicationData,
        string? xdgConfigHome)
    {
        var directories = new List<string>();
        if (!string.IsNullOrWhiteSpace(localApplicationData))
            directories.Add(Path.Combine(localApplicationData, "MediaMatch"));

        if (isWindows)
        {
            if (!string.IsNullOrWhiteSpace(environmentLocalApplicationData))
            {
                directories.Add(
                    Path.Combine(environmentLocalApplicationData, "MediaMatch"));
            }
        }
        else if (isMacOs)
        {
            directories.Add(GetMacOsProfileDirectory(userProfile));
        }
        else
        {
            directories.Add(GetXdgProfileDirectory(userProfile, xdgConfigHome));
        }

        return directories.Distinct(
                isWindows
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal)
            .ToArray();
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
        var root = Path.GetPathRoot(fullPath) ??
            throw new InvalidOperationException($"Path '{path}' has no root.");
        var resolvedPath = root;
        var segments = fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            var candidate = Path.Combine(resolvedPath, segment);
            if (Directory.Exists(candidate))
            {
                var resolved = new DirectoryInfo(candidate).ResolveLinkTarget(true);
                resolvedPath = resolved?.FullName ?? candidate;
                continue;
            }

            if (File.Exists(candidate))
            {
                var resolved = new FileInfo(candidate).ResolveLinkTarget(true);
                resolvedPath = resolved?.FullName ?? candidate;
                continue;
            }

            resolvedPath = candidate;
        }

        return NormalizePath(resolvedPath);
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
