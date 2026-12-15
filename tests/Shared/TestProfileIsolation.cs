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
        var realProfileDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaMatch");
        var settingsDirectory = Environment.GetEnvironmentVariable(SettingsDirectoryVariable);
        var logDirectory = Environment.GetEnvironmentVariable(LogDirectoryVariable);

        ValidateConfiguredPath(
            SettingsDirectoryVariable,
            settingsDirectory,
            realProfileDirectory);
        ValidateConfiguredPath(
            LogDirectoryVariable,
            logDirectory,
            realProfileDirectory);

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

    internal static void ValidateConfiguredPath(
        string variableName,
        string? configuredPath,
        string realProfileDirectory)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return;

        var configuredFullPath = NormalizePath(configuredPath);
        var realFullPath = NormalizePath(realProfileDirectory);
        if (PathsOverlap(configuredFullPath, realFullPath))
        {
            throw new InvalidOperationException(
                $"{variableName} resolves to '{configuredFullPath}', which overlaps the " +
                $"real MediaMatch profile '{realFullPath}'. Tests must use an isolated temp path.");
        }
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
