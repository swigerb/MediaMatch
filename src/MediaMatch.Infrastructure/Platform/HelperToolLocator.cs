using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Platform;

/// <summary>
/// Finds helper tools from the user's choice, the absolute folders on the search path and the
/// standard install folders. The result never depends on the current folder.
/// </summary>
public sealed class HelperToolLocator : IHelperToolLocator
{
    private readonly Func<string?> _searchPath;
    private readonly IReadOnlyList<string> _installFolders;
    private HelperToolSettings _settings;

    /// <summary>Initializes the locator with the saved tool choices.</summary>
    /// <param name="settings">The saved choices; tools are found automatically when omitted.</param>
    /// <param name="searchPath">Reads the search path; the PATH variable when omitted.</param>
    /// <param name="installFolders">Folders to look in after the search path; the platform's when omitted.</param>
    public HelperToolLocator(
        HelperToolSettings? settings = null,
        Func<string?>? searchPath = null,
        IReadOnlyList<string>? installFolders = null)
    {
        _settings = settings ?? new HelperToolSettings();
        _searchPath = searchPath ?? (() => Environment.GetEnvironmentVariable("PATH"));
        _installFolders = installFolders ?? GetInstallFolders();
    }

    /// <inheritdoc />
    public void Apply(HelperToolSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Volatile.Write(ref _settings, settings);
    }

    /// <inheritdoc />
    public string? Find(HelperTool tool)
    {
        if (tool is HelperTool.ScriptShell)
        {
            var shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
                : "/bin/bash";
            return HelperToolCheck.IsProgram(shell) ? shell : null;
        }

        // A choice that stopped working is reported as missing, not replaced by another copy.
        var chosen = Volatile.Read(ref _settings).GetPath(tool);
        if (!string.IsNullOrWhiteSpace(chosen))
            return HelperToolCheck.IsProgram(chosen) ? Path.GetFullPath(chosen) : null;

        var fileName = HelperToolCheck.GetName(tool) + (OperatingSystem.IsWindows() ? ".exe" : "");
        return (_searchPath() ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => folder.Trim('"'))
            .Concat(_installFolders)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.GetFullPath(Path.Combine(folder, fileName)))
            .FirstOrDefault(HelperToolCheck.IsProgram);
    }

    private static string[] GetInstallFolders() =>
        OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ffmpeg", "bin")]
            : ["/usr/local/bin", "/usr/bin", "/opt/homebrew/bin", "/opt/local/bin"];
}
