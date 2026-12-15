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
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool CanDownload => !IsBusy;

    public bool CanRemove => !IsBusy && IsInstalled;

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
            var settings = await _settingsRepository.LoadAsync().ConfigureAwait(false);
            IncludeTv = settings.Metadata.LocalImdbIndex.IncludeTv;
            await RefreshStatusAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetError($"The local index status could not be read: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    public async Task DownloadIndexAsync()
    {
        if (IsBusy || !await ConfirmTermsAsync().ConfigureAwait(false))
            return;

        IsBusy = true;
        _operationCancellation = new CancellationTokenSource();
        try
        {
            ClearError();
            ProgressText = "Preparing index download...";
            var progress = new Progress<LocalImdbIndexProgress>(
                item => ProgressText = item.Message);
            var result = await _commands
                .UpdateAsync(
                    IncludeTv,
                    acceptTerms: true,
                    progress,
                    _operationCancellation.Token)
                .ConfigureAwait(false);
            if (result.ExitCode != MediaMatchExitCodes.Success)
            {
                SetError(result.Message ?? "The local IMDb index could not be updated.");
                return;
            }

            ProgressText = string.Empty;
            await RefreshStatusAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProgressText = "Index update cancelled. The previous index was preserved.";
            await RefreshStatusAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetError($"The local index update failed: {ex.Message}");
            await RefreshStatusAsync().ConfigureAwait(false);
        }
        finally
        {
            _operationCancellation?.Dispose();
            _operationCancellation = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void CancelDownload() =>
        _operationCancellation?.Cancel();

    [RelayCommand(CanExecute = nameof(CanRemove))]
    public async Task RemoveIndexAsync()
    {
        if (IsBusy || !await ConfirmRemoveAsync().ConfigureAwait(false))
            return;

        IsBusy = true;
        try
        {
            ClearError();
            var result = await _commands.RemoveAsync().ConfigureAwait(false);
            if (result.ExitCode != MediaMatchExitCodes.Success)
            {
                SetError(result.Message ?? "The local IMDb index could not be removed.");
                return;
            }
            ProgressText = string.Empty;
            await RefreshStatusAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetError($"The local index could not be removed: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshStatusAsync()
    {
        var status = await _index.GetStatusAsync().ConfigureAwait(false);
        IsInstalled = status.IsInstalled;
        StatusText = status.IsInstalled
            ? $"Installed: {status.TitleCount:N0} titles · {status.LastUpdatedUtc:yyyy-MM-dd} · {FormatBytes(status.SizeBytes)}"
            : "Not installed";
    }

    private void ClearError()
    {
        HasError = false;
        ErrorText = string.Empty;
    }

    private void SetError(string message)
    {
        HasError = true;
        ErrorText = message;
    }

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
