namespace MediaMatch.Core.Services;

/// <summary>
/// Checks for application updates and applies them.
/// </summary>
public interface IUpdateCheckService
{
    /// <summary>Gets a value indicating whether this build can check for updates.</summary>
    bool SupportsUpdateChecks { get; }

    /// <summary>Whether an update is available after the last check.</summary>
    bool IsUpdateAvailable { get; }

    /// <summary>Latest version string (e.g. "0.2.0"), or null if not checked.</summary>
    string? LatestVersion { get; }

    /// <summary>Release notes for the latest version, if available.</summary>
    string? ReleaseNotes { get; }

    /// <summary>
    /// Checks for updates asynchronously.
    /// </summary>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The explicit outcome of the update check.</returns>
    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default);

    /// <summary>
    /// Downloads and applies the available update, then restarts the application.
    /// </summary>
    /// <param name="ct">A cancellation token.</param>
    Task DownloadAndApplyAsync(CancellationToken ct = default);
}

/// <summary>The explicit outcome of an application update check.</summary>
public enum UpdateCheckStatus
{
    /// <summary>The update state is not known.</summary>
    Unknown,

    /// <summary>Update checks are unsupported by this build.</summary>
    Unsupported,

    /// <summary>No update is currently available.</summary>
    UpToDate,

    /// <summary>An update is available.</summary>
    UpdateAvailable
}

/// <summary>Details returned by an update check.</summary>
public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string? LatestVersion = null,
    string? ReleaseNotes = null);
