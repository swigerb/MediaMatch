using System.Reflection;
using System.Runtime.InteropServices;
using MediaMatch.Application.Services;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

/// <summary>How the running executable was installed, inferred from its location.</summary>
public enum InstallMethod
{
    Unknown,
    WinGet,
    Homebrew,
    MicrosoftStore,
    Script,
    Development
}

/// <summary>Host facts shown by <c>info</c> and used by <c>upgrade</c>. Contains paths only, never secrets.</summary>
public sealed record CommandHostInfo(
    string Host,
    string InformationalVersion,
    string? ExecutablePath,
    string SettingsDirectory,
    string LogDirectory,
    string UndoJournalPath,
    string AuditLogPath)
{
    public const string DocumentationUrl = "https://github.com/swigerb/MediaMatch#readme";
    public const string IssuesUrl = "https://github.com/swigerb/MediaMatch/issues";
    public const string ReleasesUrl = "https://github.com/swigerb/MediaMatch/releases/latest";

    public static CommandHostInfo Create(string host, Assembly assembly, MediaMatchPaths paths) =>
        new(host,
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
            Environment.ProcessPath,
            paths.SettingsDirectory,
            paths.LogDirectory,
            paths.UndoJournalPath,
            Path.Combine(paths.SettingsDirectory, RenameAuditLog.FileName));

    /// <summary>Gets the version without build metadata.</summary>
    public string Version => ReleaseVersion.StripMetadata(InformationalVersion);

    /// <summary>Gets the source commit recorded after '+' in the informational version, if any.</summary>
    public string? Commit
    {
        get
        {
            var separator = InformationalVersion.IndexOf('+', StringComparison.Ordinal);
            return separator < 0 || separator == InformationalVersion.Length - 1
                ? null
                : InformationalVersion[(separator + 1)..];
        }
    }
}

/// <summary>Detects the install method from the executable path. No process is started.</summary>
public static class InstallMethodDetector
{
    public static InstallMethod Detect(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return InstallMethod.Unknown;
        var path = executablePath.Replace('\\', '/');
        bool Has(string segment) => path.Contains(segment, StringComparison.OrdinalIgnoreCase);

        if (Has("/WindowsApps/"))
            return InstallMethod.MicrosoftStore;
        if (Has("/Microsoft/WinGet/Packages/") || Has("/Microsoft/WinGet/Links/"))
            return InstallMethod.WinGet;
        if (Has("/Cellar/") || Has("/homebrew/") || Has("/linuxbrew/"))
            return InstallMethod.Homebrew;
        if (Has("/bin/Debug/") || Has("/bin/Release/"))
            return InstallMethod.Development;
        if (Has("/.mediamatch/") || Has("/.local/share/mediamatch/") || Has("/.local/bin/mediamatch"))
            return InstallMethod.Script;
        return InstallMethod.Unknown;
    }

    public static string Name(InstallMethod method) =>
        method switch
        {
            InstallMethod.WinGet => "winget",
            InstallMethod.Homebrew => "homebrew",
            InstallMethod.MicrosoftStore => "microsoft-store",
            InstallMethod.Script => "script",
            InstallMethod.Development => "development",
            _ => "unknown"
        };

    /// <summary>Returns the command a user runs to upgrade, or null when only instructions apply.</summary>
    public static string? UpgradeCommand(InstallMethod method, string? version = null) =>
        method switch
        {
            InstallMethod.WinGet => "winget upgrade --id swigerb.MediaMatch --exact",
            InstallMethod.Homebrew => "brew upgrade swigerb/tap/mediamatch",
            InstallMethod.Script when Version.TryParse(version, out var parsed) &&
                parsed.Build >= 0 && parsed.Revision < 0 && parsed.ToString() == version =>
                $"sh install.sh v{parsed}",
            _ => null
        };

    public static string UpgradeInstructions(InstallMethod method, string? releaseUrl, string? version = null) =>
        method switch
        {
            InstallMethod.WinGet or InstallMethod.Homebrew => $"Run: {UpgradeCommand(method)}",
            InstallMethod.Script when UpgradeCommand(method, version) is { } command =>
                $"Download and review install.sh from {releaseUrl ?? CommandHostInfo.ReleasesUrl}, then run: {command}",
            InstallMethod.MicrosoftStore =>
                "This copy is managed by the Microsoft Store; update it from the Store app (Library > Get updates).",
            InstallMethod.Development => "This is a development build; pull and rebuild from source.",
            _ => $"Download the latest release from {releaseUrl ?? CommandHostInfo.ReleasesUrl} and replace this executable."
        };
}

/// <summary>Executes <c>info</c>.</summary>
public sealed class InfoCommandHandler
{
    private readonly CommandHostInfo _host;

    public InfoCommandHandler(CommandHostInfo host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        InfoRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default)
    {
        var method = InstallMethodDetector.Detect(_host.ExecutablePath);
        var item = new
        {
            version = _host.Version,
            commit = _host.Commit,
            host = _host.Host,
            runtime = RuntimeInformation.FrameworkDescription,
            runtimeIdentifier = RuntimeInformation.RuntimeIdentifier,
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            selfContained = IsSelfContained(),
            installMethod = InstallMethodDetector.Name(method),
            executablePath = _host.ExecutablePath,
            paths = new
            {
                settings = _host.SettingsDirectory,
                logs = _host.LogDirectory,
                undoJournal = _host.UndoJournalPath,
                auditLog = _host.AuditLogPath
            },
            links = new
            {
                documentation = CommandHostInfo.DocumentationUrl,
                issues = CommandHostInfo.IssuesUrl,
                releases = CommandHostInfo.ReleasesUrl
            }
        };
        if (context.OutputOptions.Format == CommandOutputFormat.Table && !context.OutputOptions.Quiet)
        {
            var writer = new CommandEventWriter(context);
            foreach (var line in new[]
                     {
                         $"MediaMatch {item.version}{(item.commit is null ? string.Empty : $" ({item.commit})")}",
                         $"Runtime: {item.runtime} {item.runtimeIdentifier} ({(item.selfContained ? "self-contained" : "framework-dependent")})",
                         $"OS: {item.os} {item.architecture}",
                         $"Install method: {item.installMethod}",
                         $"Executable: {item.executablePath ?? "<unknown>"}",
                         $"Settings: {item.paths.settings}",
                         $"Logs: {item.paths.logs}",
                         $"Undo journal: {item.paths.undoJournal}",
                         $"Audit log: {item.paths.auditLog}",
                         $"Docs: {item.links.documentation}",
                         $"Issues: {item.links.issues}"
                     })
            {
                await writer.WriteMessageAsync(line, cancellationToken: ct).ConfigureAwait(false);
            }

            return new CommandExecutionResult(request.Command, "success", MediaMatchExitCodes.Success, Errors: []);
        }

        return CommandExecutionResult.SuccessWithItems(request.Command, item);
    }

    private static bool IsSelfContained() =>
        AppContext.GetData("System.Runtime.IsSelfContained") is true or "true" or "True" ||
        string.IsNullOrEmpty(RuntimeEnvironment.GetRuntimeDirectory()) ||
        string.Equals(
            Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()),
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>Executes <c>upgrade [--check]</c>. Prints instructions; never runs a package manager.</summary>
public sealed class UpgradeCommandHandler
{
    private readonly CommandHostInfo _host;
    private readonly IReleaseFeed? _feed;

    public UpgradeCommandHandler(CommandHostInfo host, IReleaseFeed? feed)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _feed = feed;
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        UpgradeRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default)
    {
        if (_feed is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "Release checks are unavailable on this host.",
                MediaMatchExitCodes.OperationalFailure);
        }

        PublishedRelease? latest;
        try
        {
            latest = await _feed.GetLatestAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or
                                       TaskCanceledException && !ct.IsCancellationRequested)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                $"Could not check GitHub Releases ({ex.GetType().Name}). Check connectivity or proxy settings.",
                MediaMatchExitCodes.OperationalFailure);
        }

        var method = InstallMethodDetector.Detect(_host.ExecutablePath);
        var updateAvailable = latest is not null &&
            ReleaseVersion.Compare(latest.Version, _host.Version) > 0;
        var instructions = updateAvailable
            ? InstallMethodDetector.UpgradeInstructions(method, latest!.Url, latest.Version)
            : null;
        var item = new
        {
            currentVersion = _host.Version,
            latestVersion = latest?.Version,
            updateAvailable,
            installMethod = InstallMethodDetector.Name(method),
            command = updateAvailable ? InstallMethodDetector.UpgradeCommand(method, latest!.Version) : null,
            instructions,
            releaseUrl = latest?.Url
        };
        var message = latest is null
            ? "No published release was found."
            : updateAvailable
                ? request.CheckOnly
                    ? $"MediaMatch {latest.Version} is available (current {_host.Version})."
                    : $"MediaMatch {latest.Version} is available (current {_host.Version}). {instructions}"
                : $"MediaMatch {_host.Version} is up to date.";
        if (context.OutputOptions.Format == CommandOutputFormat.Table)
        {
            await new CommandEventWriter(context)
                .WriteMessageAsync(message, cancellationToken: ct)
                .ConfigureAwait(false);
            return new CommandExecutionResult(request.Command, "success", MediaMatchExitCodes.Success, Errors: []);
        }

        return CommandExecutionResult.SuccessWithItems(request.Command, item, message);
    }
}
