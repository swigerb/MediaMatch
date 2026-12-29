using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;

namespace MediaMatch.App.ViewModels;

/// <summary>Edits the watched folder on the Settings page. Every change applies at once.</summary>
public sealed partial class FolderWatchViewModel : ObservableObject
{
    private static readonly RenameAction[] Actions = [RenameAction.Move, RenameAction.Copy, RenameAction.Hardlink];

    private readonly ISettingsRepository _settingsRepository;
    private readonly Action<string, SettingsStatusSeverity> _report;
    private readonly FolderWatchService? _service;
    private readonly IFolderPickerService? _folderPicker;
    private readonly IStartupRegistration? _startup;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private Action<Action>? _dispatch;
    private bool _isLoaded;
    private bool _isShowingSaved;

    /// <summary>Initializes a new instance of the <see cref="FolderWatchViewModel"/> class.</summary>
    /// <param name="settingsRepository">Saves the choices.</param>
    /// <param name="report">Shows a problem on the page.</param>
    /// <param name="service">Does the watching.</param>
    /// <param name="folderPicker">Lets the user choose the folder.</param>
    /// <param name="startup">Starts the app with Windows.</param>
    public FolderWatchViewModel(
        ISettingsRepository settingsRepository,
        Action<string, SettingsStatusSeverity> report,
        FolderWatchService? service = null,
        IFolderPickerService? folderPicker = null,
        IStartupRegistration? startup = null)
    {
        _settingsRepository = settingsRepository;
        _report = report;
        _service = service;
        _folderPicker = folderPicker;
        _startup = startup;
        ShowStatus();
    }

    /// <summary>Gets or sets a value indicating whether the folder is watched.</summary>
    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    /// <summary>Gets the watched folder.</summary>
    [ObservableProperty]
    public partial string Folder { get; private set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether confident matches are renamed without a review.</summary>
    [ObservableProperty]
    public partial bool RenameAutomatically { get; set; }

    /// <summary>Gets the choices for an automatic rename.</summary>
    public string[] ActionLabels { get; } =
        [UiText.Get("HomeMove"), UiText.Get("HomeCopy"), UiText.Get("HomeHardlink")];

    /// <summary>Gets or sets the chosen action as an index into <see cref="ActionLabels"/>.</summary>
    [ObservableProperty]
    public partial int ActionIndex { get; set; }

    /// <summary>Gets or sets a value indicating whether Windows starts the app.</summary>
    [ObservableProperty]
    public partial bool StartsWithWindows { get; set; }

    /// <summary>Gets what starting with Windows does, or why it is off.</summary>
    [ObservableProperty]
    public partial string StartupDescription { get; private set; } = UiText.Get("FolderWatchStartup");

    /// <summary>Gets what the watcher is doing.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    /// <summary>Gets the last change, which tests wait for.</summary>
    internal Task LastChange { get; private set; } = Task.CompletedTask;

    /// <summary>Shows the saved choices. Until this is called, nothing can be changed.</summary>
    public async Task LoadAsync(FolderWatchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Show(settings);
        _isLoaded = true;
        if (_startup is null)
            return;
        try
        {
            ShowStartup(await _startup.GetAsync());
        }
        catch (Exception)
        {
            ShowStartup(StartupState.Off);
        }
    }

    /// <summary>Keeps <see cref="Status"/> current until <see cref="StopFollowing"/>.</summary>
    /// <param name="dispatch">Runs an update on the UI thread.</param>
    public void Follow(Action<Action> dispatch)
    {
        StopFollowing();
        _dispatch = dispatch;
        _service?.Changed += OnServiceChanged;
        ShowStatus();
    }

    /// <summary>Stops following, so that the app-wide watcher does not keep this page alive.</summary>
    public void StopFollowing()
    {
        _dispatch = null;
        _service?.Changed -= OnServiceChanged;
    }

    private void OnServiceChanged() => _dispatch?.Invoke(ShowStatus);

    partial void OnIsEnabledChanged(bool value) => Change(() => value ? TurnOnAsync() : SaveAsync());

    partial void OnRenameAutomaticallyChanged(bool value) => Change(SaveAsync);

    partial void OnActionIndexChanged(int value)
    {
        // A list that is being rebuilt briefly has no selection.
        if (value >= 0)
            Change(SaveAsync);
    }

    partial void OnStartsWithWindowsChanged(bool value) => Change(() => ChangeStartupAsync(value));

    private void Change(Func<Task> change)
    {
        if (_isLoaded && !_isShowingSaved)
            LastChange = change();
    }

    private async Task TurnOnAsync()
    {
        if (Folder.Length == 0 && !await ChooseFolderAsync())
        {
            ShowWithoutSaving(() => IsEnabled = false);
            return;
        }

        await SaveAsync();
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (_isLoaded && await ChooseFolderAsync())
            await SaveAsync();
    }

    private async Task<bool> ChooseFolderAsync()
    {
        if (_folderPicker is null || await _folderPicker.PickFolderAsync() is not { Length: > 0 } folder)
            return false;

        // The whole Windows drive holds videos that belong to apps, which must keep their names.
        var windowsDrive = Path.GetPathRoot(Environment.SystemDirectory);
        if (!string.IsNullOrEmpty(windowsDrive) &&
            string.Equals(folder, windowsDrive, StringComparison.OrdinalIgnoreCase))
        {
            _report(UiText.Get("FolderWatchWindowsDrive"), SettingsStatusSeverity.Error);
            return false;
        }

        Folder = folder;
        return true;
    }

    private async Task SaveAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            await _settingsRepository.UpdateAsync(settings => settings.FolderWatch = new FolderWatchSettings
            {
                Enabled = IsEnabled && Folder.Length > 0,
                Folder = Folder,
                RenameAutomatically = RenameAutomatically,
                Action = Actions[Math.Clamp(ActionIndex, 0, Actions.Length - 1)]
            });
            _service?.Wake();
        }
        catch (Exception)
        {
            _report(UiText.Get("ConfigFileHandlingFailed"), SettingsStatusSeverity.Error);
            await ShowSavedAsync();
        }
        finally
        {
            _saveGate.Release();
        }
    }

    // The switches must not claim something that isn't saved, above all not automatic renaming.
    private async Task ShowSavedAsync()
    {
        try
        {
            Show((await _settingsRepository.LoadAsync()).FolderWatch);
        }
        catch (Exception)
        {
            Show(new FolderWatchSettings());
        }
    }

    private async Task ChangeStartupAsync(bool on)
    {
        if (_startup is null)
            return;
        try
        {
            ShowStartup(await _startup.SetAsync(on));
        }
        catch (Exception)
        {
            _report(UiText.Get("FolderWatchStartupFailed"), SettingsStatusSeverity.Error);
            ShowWithoutSaving(() => StartsWithWindows = !on);
        }
    }

    private void Show(FolderWatchSettings settings) => ShowWithoutSaving(() =>
    {
        Folder = settings.Folder;
        IsEnabled = settings.Enabled;
        RenameAutomatically = settings.RenameAutomatically;
        ActionIndex = Math.Max(0, Array.IndexOf(Actions, settings.Action));
    });

    private void ShowStartup(StartupState state)
    {
        ShowWithoutSaving(() => StartsWithWindows = state == StartupState.On);
        StartupDescription = UiText.Get(state == StartupState.TurnedOffInWindows
            ? "FolderWatchStartupBlocked"
            : "FolderWatchStartup");
    }

    private void ShowWithoutSaving(Action show)
    {
        _isShowingSaved = true;
        try
        {
            show();
        }
        finally
        {
            _isShowingSaved = false;
        }
    }

    private void ShowStatus() => Status = _service?.Status switch
    {
        FolderWatchStatus.Watching when _service.Waiting.Count > 0 =>
            UiText.Format("FolderWatchStatusWaiting", _service.Waiting.Count),
        FolderWatchStatus.Watching => UiText.Get("FolderWatchStatusWatching"),
        FolderWatchStatus.FolderUnavailable => UiText.Get("FolderWatchStatusUnavailable"),
        FolderWatchStatus.WatchedElsewhere => UiText.Get("FolderWatchStatusElsewhere"),
        _ => UiText.Get("FolderWatchStatusOff")
    };
}
