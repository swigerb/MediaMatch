using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.App.ViewModels;

/// <summary>Drives the opt-in local IMDb index settings card.</summary>
public sealed partial class LocalImdbIndexViewModel : ViewModelBase
{
    private readonly ILocalImdbIndexService _index;
    private readonly LocalImdbIndexCommandService _commands;
    private readonly ISettingsRepository _settingsRepository;
    private CancellationTokenSource? _operationCancellation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyCanExecuteChangedFor(nameof(DownloadIndexCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveIndexCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IncludeTv { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyCanExecuteChangedFor(nameof(RemoveIndexCommand))]
    public partial bool IsInstalled { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Not installed";

    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProgressPhase { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressBarValue))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    public partial double? ProgressPercent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadActionText))]
    public partial bool NeedsRepair { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool CanDownload => !IsBusy;

    public bool CanRemove => !IsBusy && IsInstalled;

    public double ProgressBarValue => ProgressPercent ?? 0;

    public bool IsProgressIndeterminate => !ProgressPercent.HasValue;

    public string DownloadActionText => NeedsRepair
        ? "Repair / Re-download"
        : "Download / Update Index";

    public Func<Task<bool>> ConfirmTermsAsync { get; set; } =
        () => Task.FromResult(false);

    public Func<Task<bool>> ConfirmRemoveAsync { get; set; } =
        () => Task.FromResult(false);

    public LocalImdbIndexViewModel(
        ILocalImdbIndexService index,
        LocalImdbIndexCommandService commands,
        ISettingsRepository settingsRepository)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(settingsRepository);
        _index = index;
        _commands = commands;
        _settingsRepository = settingsRepository;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsBusy)
            return;

        try
        {
            ClearError();
            var settings = await _settingsRepository.LoadAsync();
            IncludeTv = settings.Metadata.LocalImdbIndex.IncludeTv;
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            IsInstalled = _index.IsInstalled;
            SetError(GetIndexProblemMessage(ex), needsRepair: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    public async Task DownloadIndexAsync()
    {
        if (IsBusy)
            return;

        try
        {
            if (!await ConfirmTermsAsync())
                return;

            IsBusy = true;
            _operationCancellation = new CancellationTokenSource();
            ClearError();
            SetProgress("Preparing", null, "Preparing index download...");
            var progress = new Progress<LocalImdbIndexProgress>(
                item => SetProgress(
                    item.Phase,
                    GetProgressPercent(item.Completed, item.Total),
                    item.Message));
            var result = await _commands
                .UpdateAsync(
                    IncludeTv,
                    acceptTerms: true,
                    progress,
                    _operationCancellation.Token);
            if (result.ExitCode != MediaMatchExitCodes.Success)
            {
                SetError(
                    "The local IMDb index could not be updated. Check your connection and choose Repair / Re-download to try again. The previous index was preserved.",
                    needsRepair: true);
                return;
            }

            ClearProgress();
            await RefreshStatusAsync();
        }
        catch (OperationCanceledException)
        {
            SetProgress(
                "Cancelled",
                null,
                "Index update cancelled. The previous index was preserved.");
            await RefreshStatusAfterFailureAsync();
        }
        catch (Exception ex)
        {
            SetError(GetIndexProblemMessage(ex), needsRepair: true);
            await RefreshStatusAfterFailureAsync();
        }
        finally
        {
            _operationCancellation?.Dispose();
            _operationCancellation = null;
            ClearProgress();
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void CancelDownload() =>
        _operationCancellation?.Cancel();

    [RelayCommand(CanExecute = nameof(CanRemove))]
    public async Task RemoveIndexAsync()
    {
        if (IsBusy)
            return;

        try
        {
            if (!await ConfirmRemoveAsync())
                return;

            IsBusy = true;
            ClearError();
            var result = await _commands.RemoveAsync();
            if (result.ExitCode != MediaMatchExitCodes.Success)
            {
                SetError(
                    "The local IMDb index could not be removed. Close other MediaMatch windows and try again.");
                return;
            }
            ClearProgress();
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            SetError(
                ex is UnauthorizedAccessException or IOException
                    ? "The local IMDb index could not be removed because its files are in use or access was denied. Close other MediaMatch windows and try again."
                    : "The local IMDb index could not be removed. Try again, or restart MediaMatch before removing it.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshStatusAsync()
    {
        var status = await _index.GetStatusAsync();
        IsInstalled = status.IsInstalled;
        StatusText = status.IsInstalled
            ? $"Installed: {status.TitleCount:N0} titles · {status.LastUpdatedUtc:yyyy-MM-dd} · {FormatBytes(status.SizeBytes)}"
            : "Not installed";
    }

    private async Task RefreshStatusAfterFailureAsync()
    {
        try
        {
            await RefreshStatusAsync();
        }
        catch (Exception)
        {
            SetError(
                $"{ErrorText} The index status could not be refreshed; repair or remove the local index before trying again.",
                needsRepair: true);
        }
    }

    private void ClearError()
    {
        HasError = false;
        ErrorText = string.Empty;
        NeedsRepair = false;
    }

    internal void SetError(string message, bool needsRepair = false)
    {
        HasError = true;
        ErrorText = message;
        NeedsRepair = needsRepair;
    }

    private static string GetIndexProblemMessage(Exception ex) =>
        ex is InvalidDataException or NotSupportedException ||
        ex.GetType().Name.Contains("Sqlite", StringComparison.OrdinalIgnoreCase)
            ? "The local IMDb index is damaged or uses an unsupported format. Choose Repair / Re-download to replace it, or remove the corrupt index first."
            : ex is UnauthorizedAccessException or IOException
                ? "The local IMDb index could not be accessed. Close other MediaMatch windows, check access, and try Repair / Re-download."
                : "The local IMDb index could not be read. Choose Repair / Re-download, or remove the index and try again.";

    private void SetProgress(
        string phase,
        double? percent,
        string message)
    {
        ProgressPhase = phase;
        ProgressPercent = percent;
        ProgressText = message;
    }

    private void ClearProgress() =>
        SetProgress(string.Empty, null, string.Empty);

    private static double? GetProgressPercent(long completed, long? total) =>
        total is > 0
            ? Math.Clamp((double)completed / total.Value * 100, 0, 100)
            : null;

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1_000 && unit < units.Length - 1)
        {
            value /= 1_000;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }
}
