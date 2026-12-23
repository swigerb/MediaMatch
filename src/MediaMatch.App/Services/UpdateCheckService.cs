using MediaMatch.App.ViewModels;
using MediaMatch.Core.Services;

namespace MediaMatch.App.Services;

/// <summary>
/// Checks the stable GitHub release feed on request. Installation remains manual.
/// </summary>
public sealed class UpdateCheckService : IUpdateCheckService
{
    private readonly IReleaseFeed _feed;
    private readonly string _currentVersion;

    /// <inheritdoc />
    public bool SupportsUpdateChecks => true;

    /// <inheritdoc />
    public bool IsUpdateAvailable { get; private set; }

    /// <inheritdoc />
    public string? LatestVersion { get; private set; }

    /// <inheritdoc />
    public string? ReleaseNotes => null;

    public UpdateCheckService(IReleaseFeed feed, string? currentVersion = null)
    {
        _feed = feed;
        _currentVersion = currentVersion ?? AppVersionFormatter.GetInformationalVersion(typeof(UpdateCheckService).Assembly);
    }

    /// <inheritdoc />
    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        IsUpdateAvailable = false;
        LatestVersion = null;
        ct.ThrowIfCancellationRequested();
        var release = await _feed.GetLatestAsync(ct).ConfigureAwait(false);
        if (release is null)
            return new UpdateCheckResult(UpdateCheckStatus.Unknown);

        IsUpdateAvailable = ReleaseVersion.Compare(release.Version, _currentVersion) > 0;
        LatestVersion = release.Version;
        return new UpdateCheckResult(
            IsUpdateAvailable ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate, LatestVersion);
    }
}
