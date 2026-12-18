using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Application.Expressions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Configuration;
using Microsoft.Extensions.Caching.Memory;
#if !MEDIAMATH_TESTS
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>Describes the user-visible outcome of a settings operation.</summary>
public enum SettingsStatusSeverity
{
    /// <summary>General information.</summary>
    Informational,
    /// <summary>The operation completed successfully.</summary>
    Success,
    /// <summary>The operation completed with a recoverable issue.</summary>
    Warning,
    /// <summary>The operation could not be completed safely.</summary>
    Error
}

/// <summary>
/// ViewModel for the Settings page — manages API keys, rename patterns, output paths,
/// theme mode, font scale settings, cache clearing, and update checks.
/// Persists settings via <see cref="ISettingsRepository"/>.
/// </summary>
public partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly IMemoryCache? _memoryCache;
    private readonly MetadataCache? _metadataCache;
    private readonly IUpdateCheckService? _updateCheckService;
    private readonly ILiveSettingsService? _liveSettingsService;
    private readonly INavigationService? _navigationService;
    private readonly IProviderKeyValidator? _providerKeyValidator;
    private readonly IExpressionEngine _expressionEngine;
    private SettingsDraft? _savedDraft;
    private bool _isApplyingSnapshot;
    private bool _isApplyingCredentialRecoveryState;
    private Task _themePersistenceTask = Task.CompletedTask;
    private int _lastPersistedThemeIndex;

    /// <summary>Gets or sets the TMDb API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestTmdbApiKeyCommand))]
    public partial string TmdbApiKey { get; set; } = string.Empty;
    partial void OnTmdbApiKeyChanged(string value)
    {
        OnPropertyChanged(nameof(HasTmdbApiKey));
        OnPropertyChanged(nameof(TmdbStatus));
        TmdbTestStatus = string.Empty;
        UpdateDirtyState();
    }

    /// <summary>Gets or sets the OMDb API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestOmdbApiKeyCommand))]
    public partial string OmdbApiKey { get; set; } = string.Empty;
    partial void OnOmdbApiKeyChanged(string value)
    {
        OnPropertyChanged(nameof(HasOmdbApiKey));
        OnPropertyChanged(nameof(OmdbStatus));
        OmdbTestStatus = string.Empty;
        UpdateDirtyState();
    }

    /// <summary>Gets or sets the TVDb API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestTvdbApiKeyCommand))]
    public partial string TvdbApiKey { get; set; } = string.Empty;
    partial void OnTvdbApiKeyChanged(string value)
    {
        OnPropertyChanged(nameof(HasTvdbApiKey));
        OnPropertyChanged(nameof(TvdbStatus));
        TvdbTestStatus = string.Empty;
        UpdateDirtyState();
    }

    /// <summary>Gets or sets the optional TVDB subscriber PIN.</summary>
    [ObservableProperty]
    public partial string TvdbPin { get; set; } = string.Empty;
    partial void OnTvdbPinChanged(string value)
    {
        TvdbTestStatus = string.Empty;
        UpdateDirtyState();
    }

    /// <summary>Gets or sets the OpenSubtitles API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestOpenSubtitlesApiKeyCommand))]
    public partial string OpenSubtitlesApiKey { get; set; } = string.Empty;
    partial void OnOpenSubtitlesApiKeyChanged(string value)
    {
        OnPropertyChanged(nameof(HasOpenSubtitlesApiKey));
        OnPropertyChanged(nameof(OpenSubtitlesStatus));
        OpenSubtitlesTestStatus = string.Empty;
        UpdateDirtyState();
    }

    /// <summary>Gets or sets the movie rename pattern template.</summary>
    [ObservableProperty]
    public partial string MovieRenamePattern { get; set; } =
        RenameSettings.DefaultMoviePattern;

    /// <summary>Gets or sets the TV series rename pattern template.</summary>
    [ObservableProperty]
    public partial string SeriesRenamePattern { get; set; } =
        RenameSettings.DefaultSeriesPattern;

    /// <summary>Gets or sets the anime rename pattern template.</summary>
    [ObservableProperty]
    public partial string AnimeRenamePattern { get; set; } =
        RenameSettings.DefaultAnimePattern;

    /// <summary>Gets or sets the output folder for renamed movies.</summary>
    [ObservableProperty]
    public partial string MovieOutputFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the output folder for renamed TV series.</summary>
    [ObservableProperty]
    public partial string SeriesOutputFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the live rename preview text.</summary>
    [ObservableProperty]
    public partial string RenamePreview { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether settings are being saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveSettings))]
    [NotifyPropertyChangedFor(nameof(NeedsSettingsLoadRetry))]
    [NotifyPropertyChangedFor(nameof(CanDiscardSettings))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardSettingsCommand))]
    public partial bool IsSaving { get; set; }

    /// <summary>Gets or sets a value indicating whether settings are being loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveSettings))]
    [NotifyPropertyChangedFor(nameof(NeedsSettingsLoadRetry))]
    [NotifyPropertyChangedFor(nameof(CanDiscardSettings))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardSettingsCommand))]
    public partial bool IsLoading { get; set; }

    /// <summary>Gets or sets a value indicating whether persisted settings loaded successfully.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveSettings))]
    [NotifyPropertyChangedFor(nameof(NeedsSettingsLoadRetry))]
    [NotifyPropertyChangedFor(nameof(CanDiscardSettings))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardSettingsCommand))]
    public partial bool HasLoadedSettings { get; set; }

    /// <summary>Gets a value indicating whether settings can be safely saved.</summary>
    public bool CanSaveSettings => HasLoadedSettings && !IsLoading && !IsSaving;

    /// <summary>Gets a value indicating whether the loaded settings have unsaved edits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscardSettings))]
    [NotifyCanExecuteChangedFor(nameof(DiscardSettingsCommand))]
    public partial bool IsDirty { get; set; }

    /// <summary>Gets a value indicating whether edits can be discarded.</summary>
    public bool CanDiscardSettings =>
        HasLoadedSettings &&
        !IsLoading &&
        !IsSaving &&
        IsDirty &&
        _savedDraft is not null;

    /// <summary>Gets a value indicating whether the TMDB key is configured.</summary>
    public bool HasTmdbApiKey => !string.IsNullOrWhiteSpace(TmdbApiKey);

    /// <summary>Gets a value indicating whether the OMDb key is configured.</summary>
    public bool HasOmdbApiKey => !string.IsNullOrWhiteSpace(OmdbApiKey);

    /// <summary>Gets a value indicating whether the TVDB key is configured.</summary>
    public bool HasTvdbApiKey => !string.IsNullOrWhiteSpace(TvdbApiKey);

    /// <summary>Gets a value indicating whether the OpenSubtitles key is configured.</summary>
    public bool HasOpenSubtitlesApiKey =>
        !string.IsNullOrWhiteSpace(OpenSubtitlesApiKey);

    public bool CanTestTmdbApiKey => HasTmdbApiKey;
    public bool CanTestOmdbApiKey => HasOmdbApiKey;
    public bool CanTestTvdbApiKey => HasTvdbApiKey;
    public bool CanTestOpenSubtitlesApiKey => HasOpenSubtitlesApiKey;

    /// <summary>Gets the display status for TMDB.</summary>
    public string TmdbStatus => HasTmdbApiKey ? "Configured" : "Optional · not configured";

    /// <summary>Gets the display status for OMDb.</summary>
    public string OmdbStatus => HasOmdbApiKey ? "Configured" : "Optional · not configured";

    /// <summary>Gets the display status for TVDB.</summary>
    public string TvdbStatus => HasTvdbApiKey ? "Configured" : "Optional · not configured";

    /// <summary>Gets the display status for OpenSubtitles.</summary>
    public string OpenSubtitlesStatus =>
        HasOpenSubtitlesApiKey ? "Configured" : "Optional · not configured";

    public bool CanClearTmdbApiKey =>
        !string.IsNullOrWhiteSpace(_savedDraft?.TmdbApiKey);
    public bool CanClearOmdbApiKey =>
        !string.IsNullOrWhiteSpace(_savedDraft?.OmdbApiKey);
    public bool CanClearTvdbApiKey =>
        !string.IsNullOrWhiteSpace(_savedDraft?.TvdbApiKey) ||
        !string.IsNullOrWhiteSpace(_savedDraft?.TvdbPin);
    public bool CanClearOpenSubtitlesApiKey =>
        !string.IsNullOrWhiteSpace(_savedDraft?.OpenSubtitlesApiKey);

    /// <summary>Providers that are ready without user-supplied credentials.</summary>
    public IReadOnlyList<ProviderReadySettings> BuiltInProviders { get; }

    [ObservableProperty]
    public partial string TmdbTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OmdbTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TvdbTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OpenSubtitlesTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowCredentialRecoveryNotice { get; set; }
    partial void OnShowCredentialRecoveryNoticeChanged(bool value)
    {
        if (value || _isApplyingCredentialRecoveryState)
            return;

        (_settingsRepository as ICredentialRecoveryState)?
            .ClearCredentialRecovery();
        CredentialRecoveryArchivePath = string.Empty;
        OnPropertyChanged(nameof(CredentialRecoveryArchivePath));
    }

    public string CredentialRecoveryArchivePath { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether this build supports update checks.</summary>
    public bool CanCheckForUpdates => _updateCheckService?.SupportsUpdateChecks == true;

    /// <summary>Gets the reason update checks are unavailable.</summary>
    public string UpdateAvailabilityText =>
        CanCheckForUpdates
            ? "Check for an application update."
            : "Unavailable in portable/preview build";

    /// <summary>Gets a value indicating whether a failed settings load can be retried.</summary>
    public bool NeedsSettingsLoadRetry =>
        !HasLoadedSettings &&
        !IsLoading &&
        StatusSeverity == SettingsStatusSeverity.Error &&
        !string.IsNullOrEmpty(StatusMessage);

    /// <summary>Gets or sets the status message displayed after save/load operations.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Gets the severity for the current status message.</summary>
    public SettingsStatusSeverity StatusSeverity { get; private set; }
        = SettingsStatusSeverity.Informational;

    /// <summary>Gets or sets a value indicating whether the first-run welcome banner is visible.</summary>
    [ObservableProperty]
    public partial bool ShowWelcomeBanner { get; set; }

    /// <summary>Gets or sets a value indicating whether an update is available.</summary>
    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; set; }

    /// <summary>Gets or sets the update message to display.</summary>
    [ObservableProperty]
    public partial string UpdateMessage { get; set; } = string.Empty;

    /// <summary>Selected theme mode index: 0=System, 1=Light, 2=Dark.</summary>
    [ObservableProperty]
    public partial int SelectedThemeIndex { get; set; }

    /// <summary>Selected font scale index: 0=Small, 1=Medium, 2=Large, 3=ExtraLarge.</summary>
    [ObservableProperty]
    public partial int SelectedFontScaleIndex { get; set; } = 1;

    /// <summary>Selected anime title language: 0=English, 1=Romaji.</summary>
    [ObservableProperty]
    public partial int SelectedAnimeTitleLanguageIndex { get; set; }

    /// <summary>Gets the available theme mode labels.</summary>
    public string[] ThemeOptions { get; } = ["System", "Light", "Dark"];

    /// <summary>Font scale label descriptions for the UI.</summary>
    public string[] FontScaleOptions { get; } = ["Small (12px)", "Medium (14px)", "Large (16px)", "Extra Large (18px)"];

    /// <summary>Gets the available anime title language labels.</summary>
    public string[] AnimeTitleLanguageOptions { get; } = ["English", "Romaji"];

    /// <summary>Preview text showing current font scale.</summary>
    public string FontPreviewText => "The quick brown fox jumps over the lazy dog. Media Match renames your media files automatically.";

    /// <summary>Font size in pixels for the preview TextBlock.</summary>
    public double FontPreviewSize => SelectedFontScaleIndex switch
    {
        0 => 12.0,
        2 => 16.0,
        3 => 18.0,
        _ => 14.0
    };

    /// <summary>Caption describing the current font scale selection.</summary>
    public string FontPreviewCaption => SelectedFontScaleIndex switch
    {
        0 => "Small — 12px base size",
        1 => "Medium — 14px base size (default)",
        2 => "Large — 16px base size",
        3 => "Extra Large — 18px base size",
        _ => "Medium — 14px base size"
    };

    partial void OnMovieRenamePatternChanged(string value)
    {
        UpdateRenamePreview();
        UpdateDirtyState();
    }

    partial void OnSeriesRenamePatternChanged(string value)
    {
        UpdateRenamePreview();
        UpdateDirtyState();
    }

    partial void OnAnimeRenamePatternChanged(string value)
    {
        UpdateRenamePreview();
        UpdateDirtyState();
    }

    partial void OnMovieOutputFolderChanged(string value)
    {
        OnPropertyChanged(nameof(HasMovieOutputFolder));
        UpdateRenamePreview();
        UpdateDirtyState();
    }

    partial void OnSeriesOutputFolderChanged(string value)
    {
        OnPropertyChanged(nameof(HasSeriesOutputFolder));
        UpdateRenamePreview();
        UpdateDirtyState();
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        ApplyTheme((ThemeMode)value);
        UpdateDirtyState();

        if (_isApplyingSnapshot ||
            IsLoading ||
            !HasLoadedSettings ||
            _savedDraft is null ||
            _savedDraft.SelectedThemeIndex == value)
        {
            return;
        }

        _savedDraft = _savedDraft with { SelectedThemeIndex = value };
        UpdateDirtyState();
        _themePersistenceTask = PersistThemeAfterAsync(
            _themePersistenceTask,
            (ThemeMode)value);
    }

    partial void OnSelectedFontScaleIndexChanged(int value)
    {
        ApplyFontScale((FontScale)value);
        OnPropertyChanged(nameof(FontPreviewCaption));
        OnPropertyChanged(nameof(FontPreviewSize));
        UpdateDirtyState();
    }

    partial void OnSelectedAnimeTitleLanguageIndexChanged(int value) =>
        UpdateDirtyState();

    /// <summary>Gets a value indicating whether a movie output folder is configured.</summary>
    public bool HasMovieOutputFolder => !string.IsNullOrWhiteSpace(MovieOutputFolder);

    /// <summary>Gets a value indicating whether a series output folder is configured.</summary>
    public bool HasSeriesOutputFolder => !string.IsNullOrWhiteSpace(SeriesOutputFolder);

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsViewModel"/> class.
    /// </summary>
    /// <param name="settingsRepository">The settings persistence service.</param>
    /// <param name="memoryCache">The in-memory cache to clear.</param>
    /// <param name="updateCheckService">The update check service.</param>
    /// <param name="liveSettingsService">Applies successfully persisted settings to live providers.</param>
    /// <param name="metadataCache">Persistent metadata cache to clear.</param>
    /// <param name="expressionEngine">Expression engine used to validate rename patterns.</param>
    /// <param name="navigationService">Navigation service used by the first-run action.</param>
    public SettingsViewModel(
        ISettingsRepository settingsRepository,
        IMemoryCache? memoryCache = null,
        IUpdateCheckService? updateCheckService = null,
        ILiveSettingsService? liveSettingsService = null,
        MetadataCache? metadataCache = null,
        IExpressionEngine? expressionEngine = null,
        INavigationService? navigationService = null,
        IProviderKeyValidator? providerKeyValidator = null,
        IMediaProviderRegistry? providerRegistry = null)
    {
        _settingsRepository = settingsRepository;
        _memoryCache = memoryCache;
        _updateCheckService = updateCheckService;
        _liveSettingsService = liveSettingsService;
        _metadataCache = metadataCache;
        _navigationService = navigationService;
        _providerKeyValidator = providerKeyValidator;
        _expressionEngine = expressionEngine ?? new ScribanExpressionEngine();
        BuiltInProviders = CreateBuiltInProviders(providerRegistry);
        RefreshCredentialRecoveryNotice();
        UpdateRenamePreview();
    }

    /// <summary>
    /// Loads settings from disk into the ViewModel properties.
    /// Called when the Settings page is navigated to.
    /// </summary>
    [RelayCommand]
    private async Task LoadSettingsAsync()
    {
        IsLoading = true;
        HasLoadedSettings = false;
        StatusMessage = string.Empty;

        try
        {
            var settings = await _settingsRepository.LoadAsync();
            RefreshCredentialRecoveryNotice();

            TmdbApiKey = settings.ApiKeys.TmdbApiKey;
            OmdbApiKey = settings.ApiKeys.OmdbApiKey;
            TvdbApiKey = settings.ApiKeys.TvdbApiKey;
            TvdbPin = settings.ApiKeys.TvdbPin;
            OpenSubtitlesApiKey = settings.ApiKeys.OpenSubtitlesApiKey;

            MovieRenamePattern = settings.RenamePatterns.MoviePattern;
            SeriesRenamePattern = settings.RenamePatterns.SeriesPattern;
            AnimeRenamePattern = settings.RenamePatterns.AnimePattern;

            MovieOutputFolder = settings.OutputFolders.MoviesRoot;
            SeriesOutputFolder = settings.OutputFolders.SeriesRoot;

            SelectedThemeIndex = (int)settings.ThemeMode;
            SelectedFontScaleIndex = (int)settings.FontScale;
            SelectedAnimeTitleLanguageIndex = (int)settings.AnimeTitleLanguage;
            CaptureSavedDraft();
            HasLoadedSettings = true;
        }
        catch
        {
            SetStatus(
                "Settings could not be loaded. Existing settings were not changed. Values shown are not your saved settings and cannot be saved. Fix file access or encryption, then choose Retry.",
                SettingsStatusSeverity.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSaveSettings))]
    private async Task SaveSettingsAsync()
    {
        if (!CanSaveSettings)
        {
            SetStatus(
                "Settings cannot be saved until persisted settings load successfully.",
                SettingsStatusSeverity.Error);
            return;
        }

        if (!ValidateApiKeys())
            return;

        if (!TryValidateRenamePatterns(out var renamePatternError))
        {
            SetStatus(
                $"Settings were not changed. {renamePatternError}",
                SettingsStatusSeverity.Error);
            return;
        }

        IsSaving = true;

        try
        {
            TmdbApiKey = TmdbApiKey.Trim();
            OmdbApiKey = OmdbApiKey.Trim();
            TvdbApiKey = TvdbApiKey.Trim();
            TvdbPin = TvdbPin.Trim();
            OpenSubtitlesApiKey = OpenSubtitlesApiKey.Trim();

            try
            {
                await _settingsRepository.UpdateAsync(settings =>
                {
                    settings.ApiKeys.TmdbApiKey = TmdbApiKey.Trim();
                    settings.ApiKeys.OmdbApiKey = OmdbApiKey.Trim();
                    settings.ApiKeys.TvdbApiKey = TvdbApiKey.Trim();
                    settings.ApiKeys.TvdbPin = TvdbPin.Trim();
                    settings.ApiKeys.OpenSubtitlesApiKey = OpenSubtitlesApiKey.Trim();
                    settings.RenamePatterns.MoviePattern = MovieRenamePattern;
                    settings.RenamePatterns.SeriesPattern = SeriesRenamePattern;
                    settings.RenamePatterns.AnimePattern = AnimeRenamePattern;
                    settings.OutputFolders.MoviesRoot = MovieOutputFolder;
                    settings.OutputFolders.SeriesRoot = SeriesOutputFolder;
                    settings.ThemeMode = (ThemeMode)SelectedThemeIndex;
                    settings.FontScale = (FontScale)SelectedFontScaleIndex;
                    settings.AnimeTitleLanguage =
                        (AnimeTitleLanguage)SelectedAnimeTitleLanguageIndex;
                });
            }
            catch (SettingsPersistenceException)
            {
                SetStatus(
                    "Settings were not changed because the save failed. Review file access or encryption and retry.",
                    SettingsStatusSeverity.Error);
                return;
            }

            RefreshCredentialRecoveryNotice();
            CaptureSavedDraft();
            ShowWelcomeBanner = false;
            if (_liveSettingsService is not null)
            {
                try
                {
                    await _liveSettingsService.ApplySavedAsync();
                }
                catch (PersistentCachePurgeException)
                {
                    SetStatus(
                        "Settings saved, but the persistent cache could not be fully cleared.",
                        SettingsStatusSeverity.Warning);
                    return;
                }
                catch (Exception)
                {
                    SetStatus(
                        "Settings were saved, but live changes could not be applied. They will be used after restart.",
                        SettingsStatusSeverity.Warning);
                    return;
                }
            }

            SetStatus(
                _liveSettingsService is null
                    ? "Settings saved."
                    : "Saved — applies to the next match.",
                SettingsStatusSeverity.Success);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDiscardSettings))]
    private void DiscardSettings()
    {
        if (_savedDraft is null)
            return;

        _isApplyingSnapshot = true;
        try
        {
            TmdbApiKey = _savedDraft.TmdbApiKey;
            OmdbApiKey = _savedDraft.OmdbApiKey;
            TvdbApiKey = _savedDraft.TvdbApiKey;
            TvdbPin = _savedDraft.TvdbPin;
            OpenSubtitlesApiKey = _savedDraft.OpenSubtitlesApiKey;
            MovieRenamePattern = _savedDraft.MovieRenamePattern;
            SeriesRenamePattern = _savedDraft.SeriesRenamePattern;
            AnimeRenamePattern = _savedDraft.AnimeRenamePattern;
            MovieOutputFolder = _savedDraft.MovieOutputFolder;
            SeriesOutputFolder = _savedDraft.SeriesOutputFolder;
            SelectedThemeIndex = _savedDraft.SelectedThemeIndex;
            SelectedFontScaleIndex = _savedDraft.SelectedFontScaleIndex;
            SelectedAnimeTitleLanguageIndex =
                _savedDraft.SelectedAnimeTitleLanguageIndex;
        }
        finally
        {
            _isApplyingSnapshot = false;
        }

        UpdateDirtyState();
        SetStatus("Unsaved changes discarded.", SettingsStatusSeverity.Informational);
    }

    [RelayCommand]
    private void NavigateToHome() => _navigationService?.NavigateTo("home");

    [RelayCommand]
    private void ClearTmdbApiKey()
    {
        TmdbApiKey = string.Empty;
    }

    [RelayCommand]
    private void ClearOmdbApiKey()
    {
        OmdbApiKey = string.Empty;
    }

    [RelayCommand]
    private void ClearTvdbApiKey()
    {
        TvdbApiKey = string.Empty;
        TvdbPin = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanTestTmdbApiKey))]
    private async Task TestTmdbApiKeyAsync() =>
        await TestProviderKeyAsync(
            "tmdb",
            TmdbApiKey,
            secondaryCredential: null,
            setResult: result => TmdbTestStatus = result);

    [RelayCommand(CanExecute = nameof(CanTestOmdbApiKey))]
    private async Task TestOmdbApiKeyAsync() =>
        await TestProviderKeyAsync(
            "omdb",
            OmdbApiKey,
            secondaryCredential: null,
            setResult: result => OmdbTestStatus = result);

    [RelayCommand(CanExecute = nameof(CanTestTvdbApiKey))]
    private async Task TestTvdbApiKeyAsync() =>
        await TestProviderKeyAsync(
            "tvdb",
            TvdbApiKey,
            TvdbPin,
            setResult: result => TvdbTestStatus = result);

    [RelayCommand(CanExecute = nameof(CanTestOpenSubtitlesApiKey))]
    private async Task TestOpenSubtitlesApiKeyAsync() =>
        await TestProviderKeyAsync(
            "opensubtitles",
            OpenSubtitlesApiKey,
            secondaryCredential: null,
            setResult: result => OpenSubtitlesTestStatus = result);

    [RelayCommand]
    private void ClearOpenSubtitlesApiKey()
    {
        OpenSubtitlesApiKey = string.Empty;
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        var cleared = false;
        if (_metadataCache is not null)
            cleared = await _metadataCache.ClearAsync();

        if (_memoryCache is MemoryCache mc)
        {
            mc.Compact(1.0);
        }

        if (_metadataCache is null)
        {
            SetStatus(
                "Memory cache cleared. Persistent cache status is unavailable.",
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            return;
        }

        SetStatus(
            cleared ? "Cache cleared." : "Cache purge was incomplete. Some persistent entries may remain.",
            cleared
                ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success
                : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        if (_updateCheckService is null)
        {
            SetStatus("Update service not available.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            return;
        }

        try
        {
            var result = await _updateCheckService.CheckForUpdatesAsync();
            IsUpdateAvailable = result.Status == UpdateCheckStatus.UpdateAvailable;

            if (result.Status == UpdateCheckStatus.UpdateAvailable)
            {
                var version = result.LatestVersion ?? "unknown";
                UpdateMessage = $"Version {version} is available. Download and restart to update.";
                SetStatus($"Update v{version} available!", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);
            }
            else if (result.Status == UpdateCheckStatus.UpToDate)
            {
                SetStatus("You're up to date.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);
            }
            else
            {
                UpdateMessage = string.Empty;
                var message = result.Status == UpdateCheckStatus.Unsupported
                    ? "Update checks aren't supported by this build."
                    : "The application could not determine its update status.";
                SetStatus(message, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            }
        }
        catch (Exception)
        {
            SetStatus("Could not check for updates. Try again later.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void ClearMovieOutputFolder() => MovieOutputFolder = string.Empty;

    [RelayCommand]
    private void ClearSeriesOutputFolder() => SeriesOutputFolder = string.Empty;

    [RelayCommand]
    private async Task BrowseMovieOutputFolderAsync()
    {
        var path = await PickFolderAsync();
        if (path is not null) MovieOutputFolder = path;
    }

    [RelayCommand]
    private async Task BrowseSeriesOutputFolderAsync()
    {
        var path = await PickFolderAsync();
        if (path is not null) SeriesOutputFolder = path;
    }

    /// <summary>
    /// Validates API key format: must be alphanumeric hex or empty.
    /// </summary>
    private bool ValidateApiKeys()
    {
        if (!IsValidApiKey(TmdbApiKey))
        {
            SetStatus("TMDB API key contains invalid characters.", SettingsStatusSeverity.Error);
            return false;
        }
        if (!IsValidApiKey(OmdbApiKey))
        {
            SetStatus("OMDb API key contains invalid characters.", SettingsStatusSeverity.Error);
            return false;
        }
        if (!IsValidApiKey(TvdbApiKey))
        {
            SetStatus("TVDB API key contains invalid characters.", SettingsStatusSeverity.Error);
            return false;
        }
        if (!IsValidApiKey(TvdbPin))
        {
            SetStatus("TVDB subscriber PIN contains invalid characters.", SettingsStatusSeverity.Error);
            return false;
        }
        if (!IsValidApiKey(OpenSubtitlesApiKey))
        {
            SetStatus("OpenSubtitles API key contains invalid characters.", SettingsStatusSeverity.Error);
            return false;
        }
        return true;
    }

    private static bool IsValidApiKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return true; // Empty is fine — user hasn't set it yet

        var trimmed = key.Trim();
        return trimmed.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');
    }

#if MEDIAMATH_TESTS
    private static Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
#else
    private static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
#endif

    private void UpdateRenamePreview()
    {
        var bindings = RenamePreviewBindings.Create();
        RenamePreview = string.Join(
            '\n',
            FormatRenamePreview(
                "Movie",
                MovieRenamePattern,
                bindings.Movie,
                MovieOutputFolder),
            FormatRenamePreview(
                "Series",
                SeriesRenamePattern,
                bindings.Series,
                SeriesOutputFolder),
            FormatRenamePreview(
                "Anime",
                AnimeRenamePattern,
                bindings.Anime,
                SeriesOutputFolder));
    }

    private bool TryValidateRenamePatterns(out string? error)
    {
        var bindings = RenamePreviewBindings.Create();
        foreach (var candidate in new[]
        {
            ("Movie", MovieRenamePattern, bindings.Movie),
            ("Series", SeriesRenamePattern, bindings.Series),
            ("Anime", AnimeRenamePattern, bindings.Anime)
        })
        {
            if (!TryRenderRenamePattern(
                candidate.Item1,
                candidate.Item2,
                candidate.Item3,
                out _,
                out error))
                return false;
        }

        error = null;
        UpdateRenamePreview();
        return true;
    }

    private string FormatRenamePreview(
        string label,
        string pattern,
        IMediaBindings bindings,
        string outputFolder) =>
        TryRenderRenamePattern(label, pattern, bindings, out var preview, out var error)
            ? $"{label} ({(string.IsNullOrWhiteSpace(outputFolder) ? "in place" : "organized")}): " +
                FormatPreviewPath(preview, outputFolder)
            : $"{label}: Error — {error}";

    private static string FormatPreviewPath(string renderedPath, string outputFolder) =>
        string.IsNullOrWhiteSpace(outputFolder)
            ? Path.GetFileName(renderedPath)
            : Path.Combine(
                [outputFolder, .. renderedPath.Split(
                    ['/', '\\'],
                    StringSplitOptions.RemoveEmptyEntries)]);

    private bool TryRenderRenamePattern(
        string label,
        string pattern,
        IMediaBindings bindings,
        out string preview,
        out string? error)
    {
        if (!_expressionEngine.Validate(pattern, bindings, out error))
        {
            error = $"{label} pattern is invalid. {error}";
            preview = string.Empty;
            return false;
        }

        preview = _expressionEngine.Evaluate(pattern, bindings);
        if (!string.IsNullOrWhiteSpace(preview))
        {
            var extension = bindings.GetValue("extension")?.ToString();
            if (!string.IsNullOrEmpty(extension) &&
                !preview.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                preview += extension;
            }

            return true;
        }

        error = $"{label} pattern produced an empty result.";
        preview = string.Empty;
        return false;
    }

    private void CaptureSavedDraft()
    {
        _savedDraft = new SettingsDraft(
            TmdbApiKey,
            OmdbApiKey,
            TvdbApiKey,
            TvdbPin,
            OpenSubtitlesApiKey,
            MovieRenamePattern,
            SeriesRenamePattern,
            AnimeRenamePattern,
            MovieOutputFolder,
            SeriesOutputFolder,
            SelectedThemeIndex,
            SelectedFontScaleIndex,
            SelectedAnimeTitleLanguageIndex);
        _lastPersistedThemeIndex = SelectedThemeIndex;
        IsDirty = false;
        NotifyClearStateChanged();
    }

    private async Task PersistThemeAfterAsync(
        Task previousSave,
        ThemeMode themeMode)
    {
        try
        {
            await previousSave;
        }
        catch (Exception) when (previousSave.IsFaulted)
        {
            // A newer theme write supersedes the failed predecessor. Continue the
            // chain so one unexpected fault cannot block every later selection.
        }

        try
        {
            await _settingsRepository.UpdateAsync(
                settings => settings.ThemeMode = themeMode);
        }
        catch (SettingsPersistenceException)
        {
            var failedIndex = (int)themeMode;
            if (_savedDraft?.SelectedThemeIndex == failedIndex)
            {
                _savedDraft = _savedDraft with
                {
                    SelectedThemeIndex = _lastPersistedThemeIndex
                };
            }

            UpdateDirtyState();
            SetStatus(
                "Theme changed for this session, but it could not be saved. Choose Save to retry or save it later.",
                SettingsStatusSeverity.Error);
            return;
        }

        _lastPersistedThemeIndex = (int)themeMode;
        UpdateDirtyState();
        if (SelectedThemeIndex == (int)themeMode)
        {
            SetStatus(
                IsDirty
                    ? "Theme saved. Other settings still have unsaved changes."
                    : "Theme saved.",
                SettingsStatusSeverity.Success);
        }
    }

    private void UpdateDirtyState()
    {
        if (_isApplyingSnapshot ||
            IsLoading ||
            IsSaving ||
            _savedDraft is null)
        {
            return;
        }

        var current = new SettingsDraft(
            TmdbApiKey,
            OmdbApiKey,
            TvdbApiKey,
            TvdbPin,
            OpenSubtitlesApiKey,
            MovieRenamePattern,
            SeriesRenamePattern,
            AnimeRenamePattern,
            MovieOutputFolder,
            SeriesOutputFolder,
            SelectedThemeIndex,
            SelectedFontScaleIndex,
            SelectedAnimeTitleLanguageIndex);
        IsDirty = current != _savedDraft;
    }

    private void NotifyClearStateChanged()
    {
        OnPropertyChanged(nameof(CanClearTmdbApiKey));
        OnPropertyChanged(nameof(CanClearOmdbApiKey));
        OnPropertyChanged(nameof(CanClearTvdbApiKey));
        OnPropertyChanged(nameof(CanClearOpenSubtitlesApiKey));
    }

    private async Task TestProviderKeyAsync(
        string providerId,
        string credential,
        string? secondaryCredential,
        Action<string> setResult)
    {
        if (_providerKeyValidator is null)
        {
            setResult("Couldn't reach provider");
            return;
        }

        setResult("Testing…");
        var result = await _providerKeyValidator.ValidateAsync(
            providerId,
            credential,
            secondaryCredential);
        setResult(result.Message ??
            result.Status switch
            {
                ProviderKeyValidationStatus.Valid => "Valid",
                ProviderKeyValidationStatus.InvalidKey => "Invalid key",
                _ => "Couldn't reach provider"
            });
    }

    private void RefreshCredentialRecoveryNotice()
    {
        var archivePath =
            (_settingsRepository as ICredentialRecoveryState)?
                .CredentialRecoveryArchivePath;
        _isApplyingCredentialRecoveryState = true;
        try
        {
            CredentialRecoveryArchivePath =
                string.IsNullOrWhiteSpace(archivePath)
                    ? string.Empty
                    : archivePath;
            ShowCredentialRecoveryNotice =
                !string.IsNullOrWhiteSpace(archivePath);
            OnPropertyChanged(nameof(CredentialRecoveryArchivePath));
        }
        finally
        {
            _isApplyingCredentialRecoveryState = false;
        }
    }

    private static IReadOnlyList<ProviderReadySettings> CreateBuiltInProviders(
        IMediaProviderRegistry? registry)
    {
        if (registry is null)
        {
            return new ProviderReadySettings[]
            {
                new("tvmaze", "TVmaze", "TV show matching", "SettingsTvmazeReady", "TVmaze ready without configuration", true),
                new("wikidata", "Wikidata", "Movie matching", "SettingsWikidataReady", "Wikidata ready without configuration", true)
            };
        }

        var providers = registry.Providers
            // Local-index providers report live status through their own settings card;
            // this list is built once and would go stale after an index install or removal.
            .Where(provider => provider.AuthMode == ProviderAuthMode.Keyless)
            .Where(provider =>
                !provider.Id.Equals("nfo", StringComparison.OrdinalIgnoreCase) &&
                !provider.Id.Equals("xml", StringComparison.OrdinalIgnoreCase))
            .Where(provider => provider.IsConfigured)
            .Select(provider => new ProviderReadySettings(
                provider.Id,
                provider.DisplayName,
                provider.SupportedKinds switch
                {
                    var kinds when (kinds & MediaKinds.Movie) != 0 &&
                                   (kinds & (MediaKinds.TvEpisode | MediaKinds.Anime)) != 0 =>
                        "Movie and TV metadata",
                    var kinds when (kinds & MediaKinds.Movie) != 0 =>
                        "Movie matching",
                    _ => "TV show matching"
                },
                $"Settings{new string(provider.Id.Where(char.IsLetterOrDigit).ToArray())}Ready",
                $"{provider.DisplayName} ready without configuration",
                provider.IsConfigured))
            .OrderBy(provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return providers;
    }

    private void SetStatus(string message, SettingsStatusSeverity severity =
        SettingsStatusSeverity.Informational)
    {
        StatusSeverity = severity;
        StatusMessage = message;
        OnPropertyChanged(nameof(NeedsSettingsLoadRetry));
    }

    private void SetStatus(string message, Microsoft.UI.Xaml.Controls.InfoBarSeverity severity) =>
        SetStatus(message, severity switch
        {
            Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success => SettingsStatusSeverity.Success,
            Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning => SettingsStatusSeverity.Warning,
            Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error => SettingsStatusSeverity.Error,
            _ => SettingsStatusSeverity.Informational
        });

    private sealed record SettingsDraft(
        string TmdbApiKey,
        string OmdbApiKey,
        string TvdbApiKey,
        string TvdbPin,
        string OpenSubtitlesApiKey,
        string MovieRenamePattern,
        string SeriesRenamePattern,
        string AnimeRenamePattern,
        string MovieOutputFolder,
        string SeriesOutputFolder,
        int SelectedThemeIndex,
        int SelectedFontScaleIndex,
        int SelectedAnimeTitleLanguageIndex);

    /// <summary>
    /// Applies the theme to the root element and updates title bar colors.
    /// </summary>
    public static void ApplyTheme(ThemeMode themeMode)
    {
#if !MEDIAMATH_TESTS
        if (App.MainWindow?.Content is FrameworkElement rootElement)
        {
            rootElement.RequestedTheme = themeMode switch
            {
                ThemeMode.Light => ElementTheme.Light,
                ThemeMode.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

            UpdateTitleBarColors(rootElement.ActualTheme);
        }
#endif
    }

    /// <summary>
    /// Applies the font scale globally by setting FontSize on the NavigationView,
    /// which cascades to all child controls via WinUI font inheritance.
    /// </summary>
    public static void ApplyFontScale(FontScale fontScale)
    {
#if !MEDIAMATH_TESTS
        if (App.MainWindow?.Content is FrameworkElement rootElement)
        {
            var baseFontSize = fontScale switch
            {
                FontScale.Small => 12.0,
                FontScale.Large => 16.0,
                FontScale.ExtraLarge => 18.0,
                _ => 14.0
            };

            // The root content is a Grid; find the NavigationView inside it
            // which is a Control and supports FontSize inheritance.
            if (rootElement is Microsoft.UI.Xaml.Controls.Panel panel)
            {
                foreach (var child in panel.Children)
                {
                    if (child is Microsoft.UI.Xaml.Controls.Control control)
                    {
                        control.FontSize = baseFontSize;
                    }
                }
            }
            else if (rootElement is Microsoft.UI.Xaml.Controls.Control rootControl)
            {
                rootControl.FontSize = baseFontSize;
            }
        }
#endif
    }

    /// <summary>
    /// Updates title bar button colors to match the current theme.
    /// </summary>
#if MEDIAMATH_TESTS
    internal static void UpdateTitleBarColors(object actualTheme)
    {
    }
#else
    internal static void UpdateTitleBarColors(ElementTheme actualTheme)
    {
        var titleBar = App.MainWindow?.AppWindow?.TitleBar;
        if (titleBar is null) return;

        TitleBarColorPolicy.Apply(
            new AppWindowTitleBarColorTarget(titleBar),
            () => App.IsHighContrastEnabled,
            actualTheme == ElementTheme.Dark);
    }

    private sealed class AppWindowTitleBarColorTarget(
        Microsoft.UI.Windowing.AppWindowTitleBar titleBar) : ITitleBarColorTarget
    {
        public TitleBarColorValue? ButtonForegroundColor
        {
            set => titleBar.ButtonForegroundColor = ToColor(value);
        }

        public TitleBarColorValue? ButtonHoverForegroundColor
        {
            set => titleBar.ButtonHoverForegroundColor = ToColor(value);
        }

        public TitleBarColorValue? ButtonHoverBackgroundColor
        {
            set => titleBar.ButtonHoverBackgroundColor = ToColor(value);
        }

        public TitleBarColorValue? ButtonPressedBackgroundColor
        {
            set => titleBar.ButtonPressedBackgroundColor = ToColor(value);
        }

        public TitleBarColorValue? ButtonBackgroundColor
        {
            set => titleBar.ButtonBackgroundColor = ToColor(value);
        }

        public TitleBarColorValue? ButtonInactiveBackgroundColor
        {
            set => titleBar.ButtonInactiveBackgroundColor = ToColor(value);
        }

        private static Windows.UI.Color? ToColor(TitleBarColorValue? value) =>
            value switch
            {
                TitleBarColorValue.White => Microsoft.UI.Colors.White,
                TitleBarColorValue.Black => Microsoft.UI.Colors.Black,
                TitleBarColorValue.WhiteHover => Windows.UI.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF),
                TitleBarColorValue.BlackHover => Windows.UI.Color.FromArgb(0x33, 0x00, 0x00, 0x00),
                TitleBarColorValue.WhitePressed => Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF),
                TitleBarColorValue.BlackPressed => Windows.UI.Color.FromArgb(0x66, 0x00, 0x00, 0x00),
                TitleBarColorValue.Transparent => Microsoft.UI.Colors.Transparent,
                _ => null
            };
    }
#endif
}

internal enum TitleBarColorValue
{
    White,
    Black,
    WhiteHover,
    BlackHover,
    WhitePressed,
    BlackPressed,
    Transparent
}

internal interface ITitleBarColorTarget
{
    TitleBarColorValue? ButtonForegroundColor { set; }
    TitleBarColorValue? ButtonHoverForegroundColor { set; }
    TitleBarColorValue? ButtonHoverBackgroundColor { set; }
    TitleBarColorValue? ButtonPressedBackgroundColor { set; }
    TitleBarColorValue? ButtonBackgroundColor { set; }
    TitleBarColorValue? ButtonInactiveBackgroundColor { set; }
}

internal static class TitleBarColorPolicy
{
    internal static bool ShouldApplyCustomColors(bool highContrast) =>
        !highContrast;

    internal static void Apply(
        ITitleBarColorTarget target,
        Func<bool> isHighContrast,
        bool isDarkTheme)
    {
        if (!ShouldApplyCustomColors(isHighContrast()))
        {
            target.ButtonForegroundColor = null;
            target.ButtonHoverForegroundColor = null;
            target.ButtonHoverBackgroundColor = null;
            target.ButtonPressedBackgroundColor = null;
            target.ButtonBackgroundColor = null;
            target.ButtonInactiveBackgroundColor = null;
            return;
        }

        if (isDarkTheme)
        {
            target.ButtonForegroundColor = TitleBarColorValue.White;
            target.ButtonHoverForegroundColor = TitleBarColorValue.White;
            target.ButtonHoverBackgroundColor = TitleBarColorValue.WhiteHover;
            target.ButtonPressedBackgroundColor = TitleBarColorValue.WhitePressed;
        }
        else
        {
            target.ButtonForegroundColor = TitleBarColorValue.Black;
            target.ButtonHoverForegroundColor = TitleBarColorValue.Black;
            target.ButtonHoverBackgroundColor = TitleBarColorValue.BlackHover;
            target.ButtonPressedBackgroundColor = TitleBarColorValue.BlackPressed;
        }

        // Keep background transparent for Mica backdrop
        target.ButtonBackgroundColor = TitleBarColorValue.Transparent;
        target.ButtonInactiveBackgroundColor = TitleBarColorValue.Transparent;
    }
}

internal static class TitleBarThemeRefresh
{
    internal static void Dispatch(Func<Action, bool> tryEnqueue, Action update) =>
        tryEnqueue(update);
}

/// <summary>Read-only settings row for a provider that requires no API key.</summary>
public sealed class ProviderReadySettings
{
    public ProviderReadySettings(
        string id,
        string displayName,
        string description,
        string automationId,
        string automationName,
        bool isReady)
    {
        Id = id;
        DisplayName = displayName;
        Description = description;
        AutomationId = automationId;
        AutomationName = automationName;
        IsReady = isReady;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string Description { get; }
    public string AutomationId { get; }
    public string AutomationName { get; }
    public bool IsReady { get; }
}
