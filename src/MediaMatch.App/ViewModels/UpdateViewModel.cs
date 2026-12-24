using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for manual update checks on direct installations.
/// </summary>
public sealed partial class UpdateViewModel : ViewModelBase
{
    private readonly IUpdateCheckService _updateService;
    private readonly ILogger<UpdateViewModel> _logger;

    /// <summary>Gets or sets a value indicating whether an update is available.</summary>
    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; set; }

    /// <summary>Gets or sets the latest available version string.</summary>
    [ObservableProperty]
    public partial string? LatestVersion { get; set; }

    /// <summary>Gets or sets the release notes for the latest version.</summary>
    [ObservableProperty]
    public partial string? ReleaseNotes { get; set; }

    /// <summary>Gets or sets a value indicating whether an update check is in progress.</summary>
    [ObservableProperty]
    public partial bool IsChecking { get; set; }

    /// <summary>Gets or sets the status message for update operations.</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateViewModel"/> class.
    /// </summary>
    /// <param name="updateService">The update check service.</param>
    /// <param name="logger">The logger instance.</param>
    public UpdateViewModel(IUpdateCheckService updateService, ILogger<UpdateViewModel> logger)
    {
        _updateService = updateService;
        _logger = logger;
    }

    /// <summary>
    /// Checks for updates on request.
    /// </summary>
    [RelayCommand]
    private async Task CheckForUpdatesAsync(CancellationToken ct)
    {
        if (IsChecking) return;

        IsChecking = true;
        IsUpdateAvailable = false;
        LatestVersion = null;
        ReleaseNotes = null;
        StatusMessage = UiText.Get("ConfigChecking");

        try
        {
            var result = await _updateService.CheckForUpdatesAsync(ct);

            IsUpdateAvailable = result.Status == UpdateCheckStatus.UpdateAvailable;
            LatestVersion = IsUpdateAvailable ? result.LatestVersion : null;
            ReleaseNotes = IsUpdateAvailable ? result.ReleaseNotes : null;

            StatusMessage = result.Status switch
            {
                UpdateCheckStatus.UpdateAvailable =>
                    LatestVersion is null
                        ? UiText.Get("ConfigUpdateAvailable")
                        : UiText.Format("ConfigUpdateVersion", LatestVersion),
                UpdateCheckStatus.UpToDate => UiText.Get("ConfigUpToDate"),
                UpdateCheckStatus.Unsupported => UiText.Get("ConfigUnsupportedUpdates"),
                _ => UiText.Get("ConfigUpdateUnknown")
            };
        }
        catch (OperationCanceledException)
        {
            StatusMessage = null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Update check failed");
            StatusMessage = UiText.Get("ConfigCheckFailed");
        }
        finally
        {
            IsChecking = false;
        }
    }
}
