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
    private bool _isConfirming;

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
    public partial string StatusText { get; set; } = UiText.Get("ConfigNotInstalled");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadBarValue))]
    [NotifyPropertyChangedFor(nameof(IsDownloadIndeterminate))]
    public partial double? DownloadPercent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadIndeterminate))]
    public partial string DownloadText { get; set; } = string.Empty;

    /// <summary>Gets the indexing stage: Waiting, Indexing, Rebuilding, Finalizing, Complete or Cancelled.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndexIndeterminate))]
    [NotifyPropertyChangedFor(nameof(IndexBarValue))]
    public partial string IndexStage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string IndexText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadActionText))]
    public partial bool NeedsRepair { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool CanDownload => !IsBusy;

    public bool CanRemove => !IsBusy && IsInstalled;

    public double DownloadBarValue => DownloadPercent ?? 0;

    // Only an in-flight download without a known size has no measurable range.
    public bool IsDownloadIndeterminate =>
        !DownloadPercent.HasValue && !string.IsNullOrEmpty(DownloadText);

    // Title counts have no known total, so indexing stages show activity rather than a range.
    public bool IsIndexIndeterminate => IndexStage is "Indexing" or "Rebuilding" or "Finalizing";

    public double IndexBarValue => IndexStage == "Complete" ? 100 : 0;

    public string DownloadActionText => NeedsRepair
        ? UiText.Get("ConfigRepair")
        : UiText.Get("ConfigIndexDownload");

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

    // Concurrent executions keep the button enabled while its confirmation dialog is open, so the
    // dialog can return focus to it. _isConfirming still allows only one dialog at a time.
    [RelayCommand(CanExecute = nameof(CanDownload), AllowConcurrentExecutions = true)]
    public async Task DownloadIndexAsync()
    {
        if (IsBusy || _isConfirming)
            return;

        try
        {
            if (!await ConfirmAsync(ConfirmTermsAsync))
                return;

            IsBusy = true;
            _operationCancellation = new CancellationTokenSource();
            ClearError();
            SetDownload(0, UiText.Get("ConfigIndexPreparing"));
            SetIndex("Waiting", UiText.Get("ConfigIndexWaiting"));
            var progress = new Progress<LocalImdbIndexProgress>(ApplyProgress);
            var result = await _commands
                .UpdateAsync(
                    IncludeTv,
                    acceptTerms: true,
                    progress,
                    _operationCancellation.Token);
            if (result.ExitCode != MediaMatchExitCodes.Success)
            {
                SetError(
                    UiText.Get("ConfigIndexUpdateFailed"),
                    needsRepair: true);
                return;
            }

            ClearProgress();
            await RefreshStatusAsync();
        }
        catch (OperationCanceledException)
        {
            SetIndex("Cancelled", UiText.Get("ConfigIndexCancelled"));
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

    private async Task<bool> ConfirmAsync(Func<Task<bool>> confirm)
    {
        _isConfirming = true;
        try
        {
            return await confirm();
        }
        finally
        {
            _isConfirming = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemove), AllowConcurrentExecutions = true)]
    public async Task RemoveIndexAsync()
    {
        if (IsBusy || _isConfirming)
            return;

        try
        {
            if (!await ConfirmAsync(ConfirmRemoveAsync))
                return;

            IsBusy = true;
            ClearError();
            var result = await _commands.RemoveAsync();
            if (result.ExitCode != MediaMatchExitCodes.Success)
            {
                SetError(
                    UiText.Get("ConfigIndexRemoveFailed"));
                return;
            }
            ClearProgress();
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            SetError(
                ex is UnauthorizedAccessException or IOException
                    ? UiText.Get("ConfigIndexRemoveDenied")
                    : UiText.Get("ConfigIndexRemoveRetry"));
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
            ? UiText.Format("ConfigInstalled", status.TitleCount, status.LastUpdatedUtc, FormatBytes(status.SizeBytes))
            : UiText.Get("ConfigNotInstalled");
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
                UiText.Format("ConfigIndexRefreshFailed", ErrorText),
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
            ? UiText.Get("ConfigIndexDamaged")
            : ex is UnauthorizedAccessException or IOException
                ? UiText.Get("ConfigIndexAccessFailed")
                : UiText.Get("ConfigIndexReadFailed");

    private void ApplyProgress(LocalImdbIndexProgress item)
    {
        switch (item.Phase)
        {
            case "Downloading" when item.Total is long total && total > 0 && item.Completed >= total:
                SetDownload(100, UiText.Format("ConfigDownloadComplete", total / 1_000_000d));
                break;
            case "Downloading" when item.Message == "Downloading IMDb title dataset...":
                SetDownload(0, UiText.Get("ConfigDownloadingDataset"));
                break;
            case "Downloading" when item.Total is long total:
                SetDownload(
                    GetProgressPercent(item.Completed, total),
                    UiText.Format("ConfigDownloadingOf", item.Completed / 1_000_000d, total / 1_000_000d));
                break;
            case "Downloading":
                SetDownload(null, UiText.Format("ConfigDownloading", item.Completed / 1_000_000d));
                break;
            case "Indexing":
                SetIndex(
                    "Indexing",
                    item.Completed == 0
                        ? UiText.Get("ConfigIndexing")
                        : UiText.Format("ConfigIndexingCount", item.Completed));
                break;
            case "Finalizing":
                CompleteDownload();
                SetIndex(
                    item.Message == "Rebuilding search index..." ? "Rebuilding" : "Finalizing",
                    item.Message == "Rebuilding search index..."
                        ? UiText.Get("ConfigRebuilding")
                        : UiText.Get("ConfigFinalizing"));
                break;
            case "Complete":
                CompleteDownload();
                SetIndex("Complete", UiText.Format("ConfigInstalledCount", item.Completed));
                break;
        }
    }

    // The indexer consumes the download stream, so any later stage means every byte arrived.
    private void CompleteDownload()
    {
        if (DownloadPercent != 100)
            SetDownload(100, UiText.Get("ConfigDownloadDone"));
    }

    private void SetDownload(double? percent, string text)
    {
        DownloadPercent = percent;
        DownloadText = text;
    }

    private void SetIndex(string stage, string text)
    {
        IndexStage = stage;
        IndexText = text;
    }

    private void ClearProgress()
    {
        SetDownload(null, string.Empty);
        SetIndex(string.Empty, string.Empty);
    }

    private static double? GetProgressPercent(long completed, long? total) =>
        total is > 0
            ? Math.Clamp((double)completed / total.Value * 100, 0, 100)
            : null;

    private static string FormatBytes(long bytes)
    {
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1_000 && unit < 3)
        {
            value /= 1_000;
            unit++;
        }
        return unit switch
        {
            0 => UiText.Format("ConfigBytes", value),
            1 => UiText.Format("ConfigKilobytes", value),
            2 => UiText.Format("ConfigMegabytes", value),
            _ => UiText.Format("ConfigGigabytes", value)
        };
    }
}
