using System.Diagnostics;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Velopack;
using Velopack.Sources;

namespace MediaMatch.App.Services;

/// <summary>Updates an installed or portable GitHub copy with Velopack.</summary>
internal sealed class AppUpdater : IAppUpdater
{
    private const string RepositoryUrl = "https://github.com/swigerb/MediaMatch";

    private static readonly TimeSpan MutationWait = TimeSpan.FromSeconds(2);

    private readonly VerifiedUpdateManager _manager;
    private readonly IMutationBoundary _mutations;
    private readonly Func<bool> _isBusy;
    private readonly Func<bool> _hasOtherWindows;
    private readonly Func<Task> _closeApp;
    private readonly ILogger<AppUpdater> _logger;
    private CancellationTokenSource? _download;
    private VelopackAsset? _ready;

    /// <param name="manager">Finds, downloads and starts the update.</param>
    /// <param name="mutations">Held while the app closes, so that no file operation is cut off.</param>
    /// <param name="isBusy">Whether the app is working on something that a restart would stop.</param>
    /// <param name="closeApp">Saves pending settings and closes the app.</param>
    /// <param name="hasOtherWindows">Whether this copy also runs in another process.</param>
    /// <param name="logger">The logger instance.</param>
    public AppUpdater(
        VerifiedUpdateManager manager,
        IMutationBoundary mutations,
        Func<bool> isBusy,
        Func<Task> closeApp,
        Func<bool>? hasOtherWindows = null,
        ILogger<AppUpdater>? logger = null)
    {
        _manager = manager;
        _mutations = mutations;
        _isBusy = isBusy;
        _closeApp = closeApp;
        _hasOtherWindows = hasOtherWindows ?? HasOtherProcess;
        _logger = logger ?? NullLogger<AppUpdater>.Instance;
        IsSupported = manager.CanUpdate;
        if (IsSupported && manager.UpdatePendingRestart is { } pending)
            SetReady(pending);
    }

    public bool IsSupported { get; }

    public AppUpdateState State { get; private set; }

    public string? Version { get; private set; }

    public int Progress { get; private set; }

    public event Action? Changed;

    /// <summary>
    /// Creates the source of updates: the GitHub releases, or the folder that an upgrade test names in the
    /// installed <c>MediaMatch.App.runtimeconfig.json</c>.
    /// </summary>
    public static IUpdateSource CreateSource() =>
        AppContext.GetData("MediaMatch.UpdateTestFolder") is string folder
            ? new SimpleFileSource(new DirectoryInfo(folder))
            : new GithubSource(RepositoryUrl, accessToken: null, prerelease: false);

    public async Task DownloadAsync()
    {
        if (!IsSupported || State == AppUpdateState.Downloading)
            return;

        using var download = new CancellationTokenSource();
        _download = download;
        _ready = null;
        Set(AppUpdateState.Downloading, version: null);
        try
        {
            // Velopack waits for its patch tool without yielding, so keep it off the UI thread.
            var target = await Task.Run(async () =>
            {
                var update = await _manager.CheckForUpdatesAsync().WaitAsync(download.Token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The release has no package for this copy.");
                Set(AppUpdateState.Downloading, update.TargetFullRelease.Version.ToString());
                await _manager.DownloadUpdatesAsync(update, ReportProgress, download.Token).ConfigureAwait(false);
                // Velopack can finish a download that was cancelled near its end.
                download.Token.ThrowIfCancellationRequested();
                return update.TargetFullRelease;
            }, download.Token).ConfigureAwait(false);
            _logger.LogInformation("Version {Version} is downloaded and waits for a restart", target.Version);
            SetReady(target);
        }
        catch (Exception ex)
        {
            if (!download.IsCancellationRequested)
                _logger.LogWarning(ex, "The update could not be downloaded");
            Set(AppUpdateState.None, version: null);
            if (download.IsCancellationRequested)
                throw new OperationCanceledException("The download was cancelled.", ex, download.Token);
            throw;
        }
        finally
        {
            _download = null;
        }
    }

    public void CancelDownload() => _download?.Cancel();

    public async Task<AppRestartResult> RestartAsync()
    {
        if (_ready is not { } update)
            throw new InvalidOperationException("No update is ready.");
        if (_hasOtherWindows())
            return AppRestartResult.OtherWindowsOpen;
        if (_isBusy())
            return AppRestartResult.Busy;

        using var wait = new CancellationTokenSource(MutationWait);
        try
        {
            await _mutations.ExecuteAsync(async _ =>
            {
                _logger.LogInformation("Closing to install version {Version}", update.Version);
                _manager.WaitExitThenApplyUpdates(update);
                await _closeApp().ConfigureAwait(false);
            }, wait.Token).ConfigureAwait(false);
            return AppRestartResult.Restarting;
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            return AppRestartResult.Busy;
        }
    }

    private static bool HasOtherProcess()
    {
        using var current = Process.GetCurrentProcess();
        var others = Process.GetProcessesByName(current.ProcessName);
        try
        {
            return others.Any(other => other.Id != current.Id && IsThisCopy(other));
        }
        finally
        {
            foreach (var other in others)
                other.Dispose();
        }
    }

    private static bool IsThisCopy(Process process)
    {
        try
        {
            return string.Equals(
                process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It just ended, or it belongs to another user.
            return false;
        }
    }

    private void ReportProgress(int progress)
    {
        if (progress == Progress)
            return;
        Progress = progress;
        Changed?.Invoke();
    }

    private void SetReady(VelopackAsset update)
    {
        _ready = update;
        Set(AppUpdateState.Ready, update.Version.ToString());
    }

    private void Set(AppUpdateState state, string? version)
    {
        State = state;
        Version = version;
        Progress = 0;
        Changed?.Invoke();
    }
}
