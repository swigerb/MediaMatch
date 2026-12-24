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
    public partial string StatusText { get; set; } = UiText.Get("ConfigNotInstalled");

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
            SetProgress("Preparing", null, UiText.Get("ConfigIndexPreparing"));
            var progress = new Progress<LocalImdbIndexProgress>(
                item => SetProgress(
                    item.Phase,
                    GetProgressPercent(item.Completed, item.Total),
                    FormatProgress(item)));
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
            SetProgress(
                "Cancelled",
                null,
                UiText.Get("ConfigIndexCancelled"));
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

    private static string FormatProgress(LocalImdbIndexProgress item) => item.Phase switch
    {
        "Downloading" when item.Message == "Downloading IMDb title dataset..." =>
            UiText.Get("ConfigDownloadingDataset"),
        "Downloading" when item.Total is long total =>
            UiText.Format("ConfigDownloadingOf", item.Completed / 1_000_000d, total / 1_000_000d),
        "Downloading" => UiText.Format("ConfigDownloading", item.Completed / 1_000_000d),
        "Indexing" when item.Completed == 0 => UiText.Get("ConfigIndexing"),
        "Indexing" => UiText.Format("ConfigIndexingCount", item.Completed),
        "Finalizing" when item.Message == "Rebuilding search index..." => UiText.Get("ConfigRebuilding"),
        "Finalizing" => UiText.Get("ConfigFinalizing"),
        "Complete" => UiText.Format("ConfigInstalledCount", item.Completed),
        _ => item.Message
    };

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
