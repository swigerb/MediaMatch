using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.Services;

/// <summary>
/// Checks for application updates using Velopack.
/// Returns an explicit unsupported result until a real updater is integrated.
/// </summary>
public sealed class UpdateCheckService : IUpdateCheckService
{
    private readonly ILogger<UpdateCheckService> _logger;

    /// <inheritdoc />
    public bool SupportsUpdateChecks => false;

    /// <inheritdoc />
    public bool IsUpdateAvailable { get; private set; }

    /// <inheritdoc />
    public string? LatestVersion { get; private set; }

    /// <inheritdoc />
    public string? ReleaseNotes { get; private set; }

    public UpdateCheckService(ILogger<UpdateCheckService> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IsUpdateAvailable = false;
        LatestVersion = null;
        ReleaseNotes = null;
        _logger.LogInformation("Application update checks are not supported by this build");
        return Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.Unsupported));
    }

    /// <inheritdoc />
#if MEDIAMATCH_STORE
    public Task DownloadAndApplyAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask; // Microsoft Store owns updates.
    }
#else
    public async Task DownloadAndApplyAsync(CancellationToken ct = default)
    {
        if (!IsUpdateAvailable)
        {
            _logger.LogWarning("No update available to apply");
            return;
        }

        try
        {
            _logger.LogInformation("Downloading and applying update to v{Version}...", LatestVersion);

            await Task.CompletedTask;
            _logger.LogWarning("Velopack not yet integrated — update download is a no-op");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to download and apply update");
            throw;
        }
    }
#endif
}
