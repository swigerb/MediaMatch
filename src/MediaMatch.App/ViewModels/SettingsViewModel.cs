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

/// <summary>Fluent severity for an inline status pill; <see cref="None"/> hides the pill chrome.</summary>
public enum ProviderStatusTone
{
    /// <summary>No status to show.</summary>
    None,
    /// <summary>Optional or informational state.</summary>
    Neutral,
    /// <summary>Work in progress.</summary>
    Busy,
    /// <summary>Changes that still need an action, such as saving.</summary>
    Attention,
    /// <summary>Saved or verified.</summary>
    Success,
    /// <summary>A recoverable problem, such as an unreachable provider.</summary>
    Caution,
    /// <summary>A problem the user must fix.</summary>
    Critical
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
    private readonly IAppUpdater? _appUpdater;
    private Action<Action>? _dispatchAppUpdate;
    private string? _availableVersion;
    private readonly ILiveSettingsService? _liveSettingsService;
    private readonly INavigationService? _navigationService;
    private readonly IProviderKeyValidator? _providerKeyValidator;
    private readonly IExpressionEngine _expressionEngine;
    private readonly SettingsPersistenceCoordinator _settingsPersistenceCoordinator;
    private SettingsDraft? _savedDraft;
    private bool _isApplyingCredentialRecoveryState;
    private int _appearanceSaveVersion;
    private int _appearanceInputVersion;
    private int _patternSaveVersion;
    private int _patternInputVersion;
    private bool _applyingNamingStyle;
    private int _outputFolderSaveVersion;
    private int _fileHandlingSaveVersion;
    private int _mediaServerRefreshSaveVersion;
    private readonly IProviderHealthMonitor? _providerHealth;
    private readonly IExplorerMenu? _explorerMenu;
    private readonly IHelperToolLocator? _helperTools;
    private readonly IHelperToolRunner? _helperToolRunner;
    private bool _isReadingExplorerMenu;
    private Action<Action>? _dispatchProviderHealth;
    private int _tmdbTestVersion;
    private int _omdbTestVersion;
    private int _tvdbTestVersion;
    private int _openSubtitlesTestVersion;

    private static readonly TimeSpan InstantApplyDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>Gets or sets the TMDb API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTmdbApiKeyCommand))]
    public partial string TmdbApiKey { get; set; } = string.Empty;
    partial void OnTmdbApiKeyChanged(string value)
    {
        _tmdbTestVersion++;
        TmdbTestValidationStatus = null;
        OnPropertyChanged(nameof(HasTmdbApiKey));
        OnPropertyChanged(nameof(TmdbStatus));
        OnPropertyChanged(nameof(TmdbStatusTone));
        OnPropertyChanged(nameof(TmdbTestPill));
        OnPropertyChanged(nameof(ShowsTmdbStatus));
        TmdbTestStatus = string.Empty;
    }

    /// <summary>Gets or sets the OMDb API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOmdbApiKeyCommand))]
    public partial string OmdbApiKey { get; set; } = string.Empty;
    partial void OnOmdbApiKeyChanged(string value)
    {
        _omdbTestVersion++;
        OmdbTestValidationStatus = null;
        OnPropertyChanged(nameof(HasOmdbApiKey));
        OnPropertyChanged(nameof(OmdbStatus));
        OnPropertyChanged(nameof(OmdbStatusTone));
        OnPropertyChanged(nameof(OmdbTestPill));
        OnPropertyChanged(nameof(ShowsOmdbStatus));
        OmdbTestStatus = string.Empty;
    }

    /// <summary>Gets or sets the TVDb API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTvdbApiKeyCommand))]
    public partial string TvdbApiKey { get; set; } = string.Empty;
    partial void OnTvdbApiKeyChanged(string value)
    {
        _tvdbTestVersion++;
        TvdbTestValidationStatus = null;
        OnPropertyChanged(nameof(HasTvdbApiKey));
        OnPropertyChanged(nameof(TvdbStatus));
        OnPropertyChanged(nameof(TvdbStatusTone));
        OnPropertyChanged(nameof(TvdbTestPill));
        OnPropertyChanged(nameof(ShowsTvdbStatus));
        TvdbTestStatus = string.Empty;
    }

    /// <summary>Gets or sets the optional TVDB subscriber PIN.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTvdbApiKeyCommand))]
    public partial string TvdbPin { get; set; } = string.Empty;
    partial void OnTvdbPinChanged(string value)
    {
        _tvdbTestVersion++;
        TvdbTestValidationStatus = null;
        OnPropertyChanged(nameof(TvdbStatus));
        OnPropertyChanged(nameof(TvdbStatusTone));
        OnPropertyChanged(nameof(TvdbTestPill));
        OnPropertyChanged(nameof(ShowsTvdbStatus));
        TvdbTestStatus = string.Empty;
    }

    /// <summary>Gets or sets the OpenSubtitles API key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOpenSubtitlesApiKeyCommand))]
    public partial string OpenSubtitlesApiKey { get; set; } = string.Empty;
    partial void OnOpenSubtitlesApiKeyChanged(string value)
    {
        _openSubtitlesTestVersion++;
        OpenSubtitlesTestValidationStatus = null;
        OnPropertyChanged(nameof(HasOpenSubtitlesApiKey));
        OnPropertyChanged(nameof(OpenSubtitlesStatus));
        OnPropertyChanged(nameof(OpenSubtitlesStatusTone));
        OnPropertyChanged(nameof(OpenSubtitlesTestPill));
        OnPropertyChanged(nameof(ShowsOpenSubtitlesStatus));
        OpenSubtitlesTestStatus = string.Empty;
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

    /// <summary>Gets the naming style that the rename patterns follow. See <see cref="NamingStyles"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlexNamingStyle))]
    [NotifyPropertyChangedFor(nameof(IsJellyfinNamingStyle))]
    [NotifyPropertyChangedFor(nameof(IsKodiNamingStyle))]
    [NotifyPropertyChangedFor(nameof(IsInPlaceNamingStyle))]
    [NotifyPropertyChangedFor(nameof(IsCustomNamingStyle))]
    public partial string ActiveNamingStyle { get; private set; } = NamingStyles.Plex;

    /// <summary>Gets whether Plex naming is active.</summary>
    public bool IsPlexNamingStyle => ActiveNamingStyle == NamingStyles.Plex;

    /// <summary>Gets whether Jellyfin naming is active.</summary>
    public bool IsJellyfinNamingStyle => ActiveNamingStyle == NamingStyles.Jellyfin;

    /// <summary>Gets whether Kodi naming is active.</summary>
    public bool IsKodiNamingStyle => ActiveNamingStyle == NamingStyles.Kodi;

    /// <summary>Gets whether Simple In-Place naming is active.</summary>
    public bool IsInPlaceNamingStyle => ActiveNamingStyle == NamingStyles.SimpleInPlace;

    /// <summary>Gets whether custom naming is active.</summary>
    public bool IsCustomNamingStyle => ActiveNamingStyle == NamingStyles.Custom;

    /// <summary>
    /// Returns the tooltip for a pattern box: the whole pattern, which can be longer than the box,
    /// or none while the box is empty.
    /// </summary>
    public static string? PatternToolTip(string? pattern) =>
        string.IsNullOrWhiteSpace(pattern) ? null : pattern;

    /// <summary>Gets the confirmation shown beside the naming styles after one is chosen.</summary>
    [ObservableProperty]
    public partial string NamingStyleMessage { get; private set; } = string.Empty;

    /// <summary>Gets or sets whether the naming style confirmation is open.</summary>
    [ObservableProperty]
    public partial bool IsNamingStyleMessageOpen { get; set; }

    /// <summary>Gets or sets the output folder for renamed movies.</summary>
    [ObservableProperty]
    public partial string MovieOutputFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the output folder for renamed TV series.</summary>
    [ObservableProperty]
    public partial string SeriesOutputFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets whether subtitles, metadata and artwork are renamed with their video.</summary>
    [ObservableProperty]
    public partial bool RenameCompanionFiles { get; set; } = true;

    /// <summary>Gets or sets whether a Move removes source folders that it left empty.</summary>
    [ObservableProperty]
    public partial bool RemoveEmptySourceFolders { get; set; }

    /// <summary>Gets or sets whether NFO files are saved beside renamed videos.</summary>
    [ObservableProperty]
    public partial bool SaveNfoFiles { get; set; }

    /// <summary>Gets or sets whether posters are saved beside renamed videos.</summary>
    [ObservableProperty]
    public partial bool SavePosters { get; set; }

    /// <summary>Gets or sets whether backgrounds are saved beside renamed videos.</summary>
    [ObservableProperty]
    public partial bool SaveBackgrounds { get; set; }

    /// <summary>Gets the connection to Plex.</summary>
    public MediaServerConnectionViewModel Plex { get; }

    /// <summary>Gets the connection to Jellyfin.</summary>
    public MediaServerConnectionViewModel Jellyfin { get; }

    /// <summary>Gets or sets whether the saved media servers are refreshed after each rename.</summary>
    [ObservableProperty]
    public partial bool RefreshMediaServersAfterRename { get; set; }

    /// <summary>Gets the ffprobe the user chose; empty when it is found automatically.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFfprobePath))]
    public partial string FfprobePath { get; private set; } = string.Empty;

    /// <summary>Gets which ffprobe is in use.</summary>
    [ObservableProperty]
    public partial string FfprobeStatus { get; private set; } = string.Empty;

    /// <summary>Gets the ffmpeg the user chose; empty when it is found automatically.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFfmpegPath))]
    public partial string FfmpegPath { get; private set; } = string.Empty;

    /// <summary>Gets which ffmpeg is in use.</summary>
    [ObservableProperty]
    public partial string FfmpegStatus { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the user chose an ffprobe.</summary>
    public bool HasFfprobePath => FfprobePath.Length > 0;

    /// <summary>Gets a value indicating whether the user chose an ffmpeg.</summary>
    public bool HasFfmpegPath => FfmpegPath.Length > 0;

    /// <summary>Gets the watched folder.</summary>
    public FolderWatchViewModel FolderWatch { get; }

    /// <summary>Gets the AI service that suggests matches.</summary>
    public AiServiceViewModel AiService { get; }

    /// <summary>Gets the fpcalc the user chose; empty when it is found automatically.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFpcalcPath))]
    public partial string FpcalcPath { get; private set; } = string.Empty;

    /// <summary>Gets which fpcalc is in use.</summary>
    [ObservableProperty]
    public partial string FpcalcStatus { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the user chose an fpcalc.</summary>
    public bool HasFpcalcPath => FpcalcPath.Length > 0;

    /// <summary>Gets or sets the user's own AcoustID key.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAcoustIdUserKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAcoustIdUserKeyCommand))]
    public partial string AcoustIdUserKey { get; set; } = string.Empty;

    private string _savedAcoustIdUserKey = string.Empty;

    /// <summary>Gets a value indicating whether the typed AcoustID key can be saved.</summary>
    public bool CanSaveAcoustIdUserKey => CanSaveProviderCredential(AcoustIdUserKey, _savedAcoustIdUserKey);

    /// <summary>Gets a value indicating whether there is an AcoustID key to clear.</summary>
    public bool CanClearAcoustIdUserKey => CanClearProviderCredential(AcoustIdUserKey, _savedAcoustIdUserKey);

    /// <summary>Gets the folder for renamed songs; empty keeps them in their own folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMusicOutputFolder))]
    public partial string MusicOutputFolder { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether a music folder is configured.</summary>
    public bool HasMusicOutputFolder => MusicOutputFolder.Length > 0;

    /// <summary>Gets or sets whether File Explorer offers "Open in Media Match" for this copy of the app.</summary>
    [ObservableProperty]
    public partial bool ExplorerMenuEnabled { get; set; }

    /// <summary>Gets a value indicating whether the app manages the File Explorer menu itself.</summary>
    public bool ShowsExplorerMenu => _explorerMenu?.IsAvailable == true;

    /// <summary>Gets or sets the live rename preview text.</summary>
    [ObservableProperty]
    public partial string RenamePreview { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether settings are being loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSettingsLoadRetry))]
    [NotifyCanExecuteChangedFor(nameof(SaveTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAcoustIdUserKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAcoustIdUserKeyCommand))]
    public partial bool IsLoading { get; set; }

    /// <summary>Gets or sets a value indicating whether persisted settings loaded successfully.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSettingsLoadRetry))]
    [NotifyCanExecuteChangedFor(nameof(SaveTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAcoustIdUserKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAcoustIdUserKeyCommand))]
    public partial bool HasLoadedSettings { get; set; }

    /// <summary>Gets or sets a value indicating whether an explicit provider credential write is active.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOmdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTvdbApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOpenSubtitlesApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAcoustIdUserKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAcoustIdUserKeyCommand))]
    public partial bool IsSavingProvider { get; set; }

    /// <summary>Gets a value indicating whether the TMDB key is configured.</summary>
    public bool HasTmdbApiKey => !string.IsNullOrWhiteSpace(TmdbApiKey);

    /// <summary>Gets a value indicating whether the OMDb key is configured.</summary>
    public bool HasOmdbApiKey => !string.IsNullOrWhiteSpace(OmdbApiKey);

    /// <summary>Gets a value indicating whether the TVDB key is configured.</summary>
    public bool HasTvdbApiKey => !string.IsNullOrWhiteSpace(TvdbApiKey);

    /// <summary>Gets a value indicating whether the OpenSubtitles key is configured.</summary>
    public bool HasOpenSubtitlesApiKey =>
        !string.IsNullOrWhiteSpace(OpenSubtitlesApiKey);

    public bool CanTestTmdbApiKey =>
        HasTmdbApiKey && IsValidApiKey(TmdbApiKey) && !IsSavingProvider;
    public bool CanTestOmdbApiKey =>
        HasOmdbApiKey && IsValidApiKey(OmdbApiKey) && !IsSavingProvider;
    public bool CanTestTvdbApiKey =>
        HasTvdbApiKey &&
        IsValidApiKey(TvdbApiKey) &&
        IsValidApiKey(TvdbPin) &&
        !IsSavingProvider;
    public bool CanTestOpenSubtitlesApiKey =>
        HasOpenSubtitlesApiKey &&
        IsValidApiKey(OpenSubtitlesApiKey) &&
        !IsSavingProvider;

    public bool CanSaveTmdbApiKey =>
        CanSaveProviderCredential(TmdbApiKey, _savedDraft?.TmdbApiKey);
    public bool CanSaveOmdbApiKey =>
        CanSaveProviderCredential(OmdbApiKey, _savedDraft?.OmdbApiKey);
    public bool CanSaveTvdbApiKey =>
        HasLoadedSettings &&
        !IsLoading &&
        !IsSavingProvider &&
        HasTvdbApiKey &&
        IsValidApiKey(TvdbApiKey) &&
        IsValidApiKey(TvdbPin) &&
        (!string.Equals(
             TvdbApiKey.Trim(),
             _savedDraft?.TvdbApiKey,
             StringComparison.Ordinal) ||
         !string.Equals(
             TvdbPin.Trim(),
             _savedDraft?.TvdbPin,
             StringComparison.Ordinal));
    public bool CanSaveOpenSubtitlesApiKey =>
        CanSaveProviderCredential(
            OpenSubtitlesApiKey,
            _savedDraft?.OpenSubtitlesApiKey);

    /// <summary>Gets whether the TMDB key is saved; test results have their own status.</summary>
    public string TmdbStatus => GetProviderStatus(TmdbStatusTone);

    /// <summary>Gets whether the OMDb key is saved; test results have their own status.</summary>
    public string OmdbStatus => GetProviderStatus(OmdbStatusTone);

    /// <summary>Gets whether the TVDB key and PIN are saved; test results have their own status.</summary>
    public string TvdbStatus => GetProviderStatus(TvdbStatusTone);

    /// <summary>Gets whether the OpenSubtitles key is saved; test results have their own status.</summary>
    public string OpenSubtitlesStatus => GetProviderStatus(OpenSubtitlesStatusTone);

    public ProviderStatusTone TmdbStatusTone =>
        GetProviderStatusTone(TmdbApiKey, _savedDraft?.TmdbApiKey);
    public ProviderStatusTone OmdbStatusTone =>
        GetProviderStatusTone(OmdbApiKey, _savedDraft?.OmdbApiKey);
    public ProviderStatusTone TvdbStatusTone =>
        GetProviderStatusTone(
            TvdbApiKey,
            _savedDraft?.TvdbApiKey,
            TvdbPin,
            _savedDraft?.TvdbPin);
    public ProviderStatusTone OpenSubtitlesStatusTone =>
        GetProviderStatusTone(
            OpenSubtitlesApiKey,
            _savedDraft?.OpenSubtitlesApiKey);

    public ProviderStatusTone TmdbTestTone =>
        GetTestTone(TmdbTestValidationStatus, TmdbTestStatus);
    public ProviderStatusTone OmdbTestTone =>
        GetTestTone(OmdbTestValidationStatus, OmdbTestStatus);
    public ProviderStatusTone TvdbTestTone =>
        GetTestTone(TvdbTestValidationStatus, TvdbTestStatus);
    public ProviderStatusTone OpenSubtitlesTestTone =>
        GetTestTone(
            OpenSubtitlesTestValidationStatus,
            OpenSubtitlesTestStatus);

    // The key pill steps aside while the test pill says that the typed key is invalid and not saved.
    public bool ShowsTmdbStatus => !IsRejectedInput(TmdbStatusTone, TmdbTestTone);
    public string TmdbTestPill => GetTestPill(TmdbStatusTone, TmdbTestTone, TmdbTestStatus);
    public bool ShowsOmdbStatus => !IsRejectedInput(OmdbStatusTone, OmdbTestTone);
    public string OmdbTestPill => GetTestPill(OmdbStatusTone, OmdbTestTone, OmdbTestStatus);
    public bool ShowsTvdbStatus => !IsRejectedInput(TvdbStatusTone, TvdbTestTone);
    public string TvdbTestPill => GetTestPill(TvdbStatusTone, TvdbTestTone, TvdbTestStatus);
    public bool ShowsOpenSubtitlesStatus => !IsRejectedInput(OpenSubtitlesStatusTone, OpenSubtitlesTestTone);
    public string OpenSubtitlesTestPill => GetTestPill(OpenSubtitlesStatusTone, OpenSubtitlesTestTone, OpenSubtitlesTestStatus);

    public bool CanClearTmdbApiKey =>
        CanClearProviderCredential(TmdbApiKey, _savedDraft?.TmdbApiKey);
    public bool CanClearOmdbApiKey =>
        CanClearProviderCredential(OmdbApiKey, _savedDraft?.OmdbApiKey);
    public bool CanClearTvdbApiKey =>
        CanClearProviderCredential(TvdbApiKey, _savedDraft?.TvdbApiKey) ||
        CanClearProviderCredential(TvdbPin, _savedDraft?.TvdbPin);
    public bool CanClearOpenSubtitlesApiKey =>
        CanClearProviderCredential(
            OpenSubtitlesApiKey,
            _savedDraft?.OpenSubtitlesApiKey);

    /// <summary>Providers that are ready without user-supplied credentials.</summary>
    public IReadOnlyList<ProviderReadySettings> BuiltInProviders { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TmdbTestTone), nameof(TmdbTestPill), nameof(ShowsTmdbStatus))]
    public partial string TmdbTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OmdbTestTone), nameof(OmdbTestPill), nameof(ShowsOmdbStatus))]
    public partial string OmdbTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TvdbTestTone), nameof(TvdbTestPill), nameof(ShowsTvdbStatus))]
    public partial string TvdbTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenSubtitlesTestTone), nameof(OpenSubtitlesTestPill), nameof(ShowsOpenSubtitlesStatus))]
    public partial string OpenSubtitlesTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TmdbTestTone), nameof(TmdbTestPill), nameof(ShowsTmdbStatus))]
    public partial ProviderKeyValidationStatus? TmdbTestValidationStatus
        { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OmdbTestTone), nameof(OmdbTestPill), nameof(ShowsOmdbStatus))]
    public partial ProviderKeyValidationStatus? OmdbTestValidationStatus
        { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TvdbTestTone), nameof(TvdbTestPill), nameof(ShowsTvdbStatus))]
    public partial ProviderKeyValidationStatus? TvdbTestValidationStatus
        { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenSubtitlesTestTone), nameof(OpenSubtitlesTestPill), nameof(ShowsOpenSubtitlesStatus))]
    public partial ProviderKeyValidationStatus?
        OpenSubtitlesTestValidationStatus { get; set; }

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

#if MEDIAMATCH_STORE
    public bool CanCheckForUpdates => false;
    public string UpdateAvailabilityText => UiText.Get("ConfigStoreUpdates");
#else
    /// <summary>Gets a value indicating whether this build supports update checks.</summary>
    public bool CanCheckForUpdates => _updateCheckService?.SupportsUpdateChecks == true;

    /// <summary>Gets the reason update checks are unavailable.</summary>
    public string UpdateAvailabilityText =>
        _appUpdater?.IsSupported == true
            ? UiText.Get("ConfigInAppUpdates")
            : CanCheckForUpdates
            ? UiText.Get("ConfigManualUpdates")
            : UiText.Get("ConfigPortableUpdates");
#endif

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

    /// <summary>Gets whether this copy can install the update itself.</summary>
    public bool CanInstallUpdate => _appUpdater?.IsSupported == true;

    /// <summary>Gets whether an update is being downloaded.</summary>
    public bool IsUpdateDownloading => _appUpdater?.State == AppUpdateState.Downloading;

    /// <summary>Gets whether the update notification can be dismissed.</summary>
    public bool CanDismissUpdate => !IsUpdateDownloading;

    /// <summary>Gets the download progress, from 0 to 100.</summary>
    public double UpdateProgress => _appUpdater?.Progress ?? 0;

    /// <summary>Gets what the update button does next.</summary>
    public string UpdateActionText => UiText.Get(_appUpdater?.State switch
    {
        AppUpdateState.Downloading => "ConfigUpdateCancel",
        AppUpdateState.Ready => "ConfigUpdateRestart",
        _ => "ConfigUpdateNow"
    });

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
    public string[] ThemeOptions { get; } =
        [UiText.Get("ConfigSystem"), UiText.Get("ConfigLight"), UiText.Get("ConfigDark")];

    /// <summary>Font scale label descriptions for the UI.</summary>
    public string[] FontScaleOptions { get; } =
    [
        UiText.Get("ConfigSmall"),
        UiText.Get("ConfigMedium"),
        UiText.Get("ConfigLarge"),
        UiText.Get("ConfigExtraLarge")
    ];

    /// <summary>Gets the available anime title language labels.</summary>
    public string[] AnimeTitleLanguageOptions { get; } =
        [UiText.Get("ConfigEnglish"), UiText.Get("ConfigRomaji")];

    /// <summary>Preview text showing current font scale.</summary>
    public string FontPreviewText => UiText.Get("ConfigFontSample");

    /// <summary>Font size in pixels for the preview TextBlock.</summary>
    public double FontPreviewSize => TypeRamp.BaseSize((FontScale)SelectedFontScaleIndex);

    /// <summary>Caption describing the current font scale selection.</summary>
    public string FontPreviewCaption => SelectedFontScaleIndex switch
    {
        0 => UiText.Get("ConfigSmallCaption"),
        1 => UiText.Get("ConfigDefaultCaption"),
        2 => UiText.Get("ConfigLargeCaption"),
        3 => UiText.Get("ConfigExtraLargeCaption"),
        _ => UiText.Get("ConfigMediumCaption")
    };

    partial void OnMovieRenamePatternChanged(string value) => OnRenamePatternChanged();

    partial void OnSeriesRenamePatternChanged(string value) => OnRenamePatternChanged();

    partial void OnAnimeRenamePatternChanged(string value) => OnRenamePatternChanged();

    private void OnRenamePatternChanged()
    {
        UpdateRenamePreview();
        if (_applyingNamingStyle)
            return;

        if (!IsLoading)
        {
            var style = NamingStyles.Resolve(
                ActiveNamingStyle,
                MovieRenamePattern,
                SeriesRenamePattern,
                AnimeRenamePattern);
            if (style != ActiveNamingStyle)
            {
                ActiveNamingStyle = style;
                IsNamingStyleMessageOpen = false;
            }
        }

        QueuePatternPersistence();
    }

    partial void OnMovieOutputFolderChanged(string value)
    {
        OnPropertyChanged(nameof(HasMovieOutputFolder));
        UpdateRenamePreview();
        QueueOutputFolderPersistence();
    }

    partial void OnSeriesOutputFolderChanged(string value)
    {
        OnPropertyChanged(nameof(HasSeriesOutputFolder));
        UpdateRenamePreview();
        QueueOutputFolderPersistence();
    }

    partial void OnRenameCompanionFilesChanged(bool value) =>
        QueueFileHandlingPersistence();

    partial void OnRemoveEmptySourceFoldersChanged(bool value) =>
        QueueFileHandlingPersistence();

    partial void OnSaveNfoFilesChanged(bool value) =>
        QueueFileHandlingPersistence();

    partial void OnSavePostersChanged(bool value) =>
        QueueFileHandlingPersistence();

    partial void OnSaveBackgroundsChanged(bool value) =>
        QueueFileHandlingPersistence();

    partial void OnRefreshMediaServersAfterRenameChanged(bool value) =>
        QueueMediaServerRefreshPersistence(value);

    partial void OnExplorerMenuEnabledChanged(bool value)
    {
        if (_isReadingExplorerMenu || _explorerMenu is null)
            return;

        try
        {
            if (value)
                _explorerMenu.Enable();
            else
                _explorerMenu.Disable();
            SetStatus(
                UiText.Get(value ? "ConfigExplorerMenuOn" : "ConfigExplorerMenuOff"),
                SettingsStatusSeverity.Success);
        }
        catch (Exception)
        {
            SetStatus(UiText.Get("ConfigExplorerMenuFailed"), SettingsStatusSeverity.Error);
            ReadExplorerMenu();
        }
    }

    private void ReadExplorerMenu()
    {
        _isReadingExplorerMenu = true;
        ExplorerMenuEnabled = ShowsExplorerMenu && _explorerMenu!.IsEnabled;
        _isReadingExplorerMenu = false;
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        ApplyTheme((ThemeMode)value);
        QueueAppearancePersistence();
    }

    partial void OnSelectedFontScaleIndexChanged(int value)
    {
        ApplyFontScale((FontScale)value);
        OnPropertyChanged(nameof(FontPreviewCaption));
        OnPropertyChanged(nameof(FontPreviewSize));
        QueueAppearancePersistence();
    }

    partial void OnSelectedAnimeTitleLanguageIndexChanged(int value) =>
        QueueAppearancePersistence();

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
    /// <param name="settingsPersistenceCoordinator">
    /// Coordinates pending preference saves across transient Settings pages.
    /// </param>
    /// <param name="explorerMenu">Registers the File Explorer menu; the Store edition has none.</param>
    /// <param name="mediaServerTester">Tests the Plex and Jellyfin connections.</param>
    /// <param name="helperTools">Finds the helper tools in use.</param>
    /// <param name="helperToolRunner">Checks that a chosen helper tool works.</param>
    /// <param name="folderWatch">Watches the chosen folder.</param>
    /// <param name="folderPicker">Lets the user choose the watched folder.</param>
    /// <param name="startup">Starts the app with Windows.</param>
    /// <param name="appUpdater">Downloads and installs updates; the Store edition has none.</param>
    public SettingsViewModel(
        ISettingsRepository settingsRepository,
        IMemoryCache? memoryCache = null,
        IUpdateCheckService? updateCheckService = null,
        ILiveSettingsService? liveSettingsService = null,
        MetadataCache? metadataCache = null,
        IExpressionEngine? expressionEngine = null,
        INavigationService? navigationService = null,
        IProviderKeyValidator? providerKeyValidator = null,
        IMediaProviderRegistry? providerRegistry = null,
        SettingsPersistenceCoordinator? settingsPersistenceCoordinator = null,
        IProviderHealthMonitor? providerHealth = null,
        IExplorerMenu? explorerMenu = null,
        IMediaServerConnectionTester? mediaServerTester = null,
        IHelperToolLocator? helperTools = null,
        IHelperToolRunner? helperToolRunner = null,
        FolderWatchService? folderWatch = null,
        IFolderPickerService? folderPicker = null,
        IStartupRegistration? startup = null,
        IAppUpdater? appUpdater = null)
    {
        Plex = new(MediaServerKind.Plex, settingsRepository, mediaServerTester, SetStatus);
        Jellyfin = new(MediaServerKind.Jellyfin, settingsRepository, mediaServerTester, SetStatus);
        AiService = new(settingsRepository, SetStatus);
        FolderWatch = new(settingsRepository, SetStatus, folderWatch, folderPicker, startup);
        _appUpdater = appUpdater;
        _providerHealth = providerHealth;
        _explorerMenu = explorerMenu;
        _helperTools = helperTools;
        _helperToolRunner = helperToolRunner;
        _settingsRepository = settingsRepository;
        _memoryCache = memoryCache;
        _updateCheckService = updateCheckService;
        _liveSettingsService = liveSettingsService;
        _metadataCache = metadataCache;
        _navigationService = navigationService;
        _providerKeyValidator = providerKeyValidator;
        _expressionEngine = expressionEngine ?? new ScribanExpressionEngine();
        _settingsPersistenceCoordinator =
            settingsPersistenceCoordinator ?? new SettingsPersistenceCoordinator();
        BuiltInProviders = CreateBuiltInProviders(providerRegistry);
        RefreshCredentialRecoveryNotice();
        ReadExplorerMenu();
        UpdateRenamePreview();
    }

    /// <summary>Shows provider failures and recoveries until <see cref="StopProviderHealthUpdates"/>.</summary>
    /// <param name="dispatch">Runs an update on the UI thread; lookups finish on other threads.</param>
    public void StartProviderHealthUpdates(Action<Action> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (_providerHealth is null) return;
        StopProviderHealthUpdates();
        _dispatchProviderHealth = dispatch;
        _providerHealth.Changed += OnProviderHealthChanged;
        foreach (var provider in BuiltInProviders)
            provider.Health = _providerHealth.Get(provider.Id);
    }

    /// <summary>Stops following provider health, so the app-wide monitor does not keep this page alive.</summary>
    public void StopProviderHealthUpdates()
    {
        _dispatchProviderHealth = null;
        _providerHealth?.Changed -= OnProviderHealthChanged;
    }

    private void OnProviderHealthChanged(string providerId) => _dispatchProviderHealth?.Invoke(() =>
    {
        if (_dispatchProviderHealth is not null &&
            BuiltInProviders.FirstOrDefault(provider =>
                provider.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase)) is { } row)
        {
            row.Health = _providerHealth!.Get(providerId);
        }
    });

    /// <summary>Shows a running or finished update download until <see cref="StopAppUpdateProgress"/>.</summary>
    /// <param name="dispatch">Runs a change on the UI thread; the download reports from other threads.</param>
    public void StartAppUpdateProgress(Action<Action> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (_appUpdater is null) return;
        StopAppUpdateProgress();
        _dispatchAppUpdate = dispatch;
        _appUpdater.Changed += OnAppUpdateChanged;
        ShowAppUpdate();
    }

    /// <summary>Stops following the download, so the app-wide updater does not keep this page alive.</summary>
    public void StopAppUpdateProgress()
    {
        _dispatchAppUpdate = null;
        _appUpdater?.Changed -= OnAppUpdateChanged;
    }

    private void OnAppUpdateChanged() => _dispatchAppUpdate?.Invoke(() =>
    {
        if (_dispatchAppUpdate is not null)
            ShowAppUpdate();
    });

    private void ShowAppUpdate()
    {
        var state = _appUpdater?.State ?? AppUpdateState.None;
        _availableVersion = _appUpdater?.Version ?? _availableVersion;
        IsUpdateAvailable |= state != AppUpdateState.None;
        if (IsUpdateAvailable)
            UpdateMessage = UiText.Format(state switch
            {
                AppUpdateState.Downloading => "ConfigUpdateDownloading",
                AppUpdateState.Ready => "ConfigUpdateReady",
                _ => "ConfigUpdateOffer"
            }, _availableVersion ?? UiText.Get("ConfigUnknown"));

        OnPropertyChanged(nameof(IsUpdateDownloading));
        OnPropertyChanged(nameof(CanDismissUpdate));
        OnPropertyChanged(nameof(UpdateProgress));
        OnPropertyChanged(nameof(UpdateActionText));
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
            await WaitForPendingSettingsSavesAsync();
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
            ActiveNamingStyle = NamingStyles.Resolve(
                settings.RenamePatterns.NamingStyle,
                MovieRenamePattern,
                SeriesRenamePattern,
                AnimeRenamePattern);
            IsNamingStyleMessageOpen = false;

            MovieOutputFolder = settings.OutputFolders.MoviesRoot;
            SeriesOutputFolder = settings.OutputFolders.SeriesRoot;
            RenameCompanionFiles = settings.RenameCompanionFiles;
            RemoveEmptySourceFolders = settings.RemoveEmptySourceFolders;
            SaveNfoFiles = settings.SavedFiles.Nfo;
            SavePosters = settings.SavedFiles.Posters;
            SaveBackgrounds = settings.SavedFiles.Backgrounds;
            Plex.Load(settings.Plex.Url, settings.Plex.Token);
            Jellyfin.Load(settings.Jellyfin.Url, settings.Jellyfin.ApiKey);
            RefreshMediaServersAfterRename = settings.RefreshMediaServersAfterRename;
            ShowHelperTools(settings.HelperTools);
            AiService.Load(settings.LlmSettings);
            await FolderWatch.LoadAsync(settings.FolderWatch);
            _savedAcoustIdUserKey = settings.ApiKeys.AcoustIdUserKey;
            AcoustIdUserKey = _savedAcoustIdUserKey;
            MusicOutputFolder = settings.OutputFolders.MusicRoot;

            SelectedThemeIndex = (int)settings.ThemeMode;
            SelectedFontScaleIndex = (int)settings.FontScale;
            SelectedAnimeTitleLanguageIndex = (int)settings.AnimeTitleLanguage;
            CaptureSavedDraft();
            HasLoadedSettings = true;
        }
        catch
        {
            SetStatus(
                UiText.Get("ConfigLoadFailed"),
                SettingsStatusSeverity.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void NavigateToHome() => _navigationService?.NavigateTo("home");

    [RelayCommand]
    private void ApplyNamingStyle(string? style)
    {
        var namingStyle = NamingStyles.Normalize(style);
        if (namingStyle is null)
            return;

        _applyingNamingStyle = true;
        try
        {
            switch (namingStyle)
            {
                case NamingStyles.Plex:
                case NamingStyles.Jellyfin:
                case NamingStyles.Kodi:
                    MovieRenamePattern = RenameSettings.DefaultMoviePattern;
                    SeriesRenamePattern = RenameSettings.DefaultSeriesPattern;
                    AnimeRenamePattern = RenameSettings.DefaultAnimePattern;
                    break;
                case NamingStyles.SimpleInPlace:
                    MovieRenamePattern = NamingStyles.InPlaceMoviePattern;
                    SeriesRenamePattern = NamingStyles.InPlaceSeriesPattern;
                    AnimeRenamePattern = NamingStyles.InPlaceAnimePattern;
                    MovieOutputFolder = string.Empty;
                    SeriesOutputFolder = string.Empty;
                    break;
            }
        }
        finally
        {
            _applyingNamingStyle = false;
        }

        ActiveNamingStyle = namingStyle;
        QueuePatternPersistence(fromNamingStyle: true);

        // The confirmation beside the styles replaces an earlier "saved" banner at the top of the page.
        if (StatusSeverity == SettingsStatusSeverity.Success)
            StatusMessage = string.Empty;

        // Reopen the confirmation so screen readers announce it again.
        IsNamingStyleMessageOpen = false;
        NamingStyleMessage = namingStyle switch
        {
            NamingStyles.SimpleInPlace => UiText.Get("ConfigInPlaceApplied"),
            NamingStyles.Custom => UiText.Get("ConfigCustomReady"),
            _ => UiText.Format("ConfigNamingApplied", namingStyle)
        };
        IsNamingStyleMessageOpen = true;
    }

    [RelayCommand(CanExecute = nameof(CanSaveTmdbApiKey))]
    private async Task SaveTmdbApiKeyAsync()
    {
        var credential = TmdbApiKey.Trim();
        await SaveProviderCredentialAsync(
            "TMDB",
            () => _settingsRepository.UpdateAsync(
                settings => settings.ApiKeys.TmdbApiKey = credential),
            () =>
            {
                if (_savedDraft is not null)
                    _savedDraft = _savedDraft with { TmdbApiKey = credential };
                if (string.Equals(
                        TmdbApiKey.Trim(),
                        credential,
                        StringComparison.Ordinal))
                {
                    TmdbApiKey = credential;
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanSaveOmdbApiKey))]
    private async Task SaveOmdbApiKeyAsync()
    {
        var credential = OmdbApiKey.Trim();
        await SaveProviderCredentialAsync(
            "OMDb",
            () => _settingsRepository.UpdateAsync(
                settings => settings.ApiKeys.OmdbApiKey = credential),
            () =>
            {
                if (_savedDraft is not null)
                    _savedDraft = _savedDraft with { OmdbApiKey = credential };
                if (string.Equals(
                        OmdbApiKey.Trim(),
                        credential,
                        StringComparison.Ordinal))
                {
                    OmdbApiKey = credential;
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanSaveTvdbApiKey))]
    private async Task SaveTvdbApiKeyAsync()
    {
        var credential = TvdbApiKey.Trim();
        var pin = TvdbPin.Trim();
        await SaveProviderCredentialAsync(
            "TVDB",
            () => _settingsRepository.UpdateAsync(settings =>
            {
                settings.ApiKeys.TvdbApiKey = credential;
                settings.ApiKeys.TvdbPin = pin;
            }),
            () =>
            {
                if (_savedDraft is not null)
                {
                    _savedDraft = _savedDraft with
                    {
                        TvdbApiKey = credential,
                        TvdbPin = pin
                    };
                }
                if (string.Equals(
                        TvdbApiKey.Trim(),
                        credential,
                        StringComparison.Ordinal))
                {
                    TvdbApiKey = credential;
                }
                if (string.Equals(
                        TvdbPin.Trim(),
                        pin,
                        StringComparison.Ordinal))
                {
                    TvdbPin = pin;
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanSaveOpenSubtitlesApiKey))]
    private async Task SaveOpenSubtitlesApiKeyAsync()
    {
        var credential = OpenSubtitlesApiKey.Trim();
        await SaveProviderCredentialAsync(
            "OpenSubtitles",
            () => _settingsRepository.UpdateAsync(
                settings => settings.ApiKeys.OpenSubtitlesApiKey = credential),
            () =>
            {
                if (_savedDraft is not null)
                {
                    _savedDraft = _savedDraft with
                    {
                        OpenSubtitlesApiKey = credential
                    };
                }
                if (string.Equals(
                        OpenSubtitlesApiKey.Trim(),
                        credential,
                        StringComparison.Ordinal))
                {
                    OpenSubtitlesApiKey = credential;
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanClearTmdbApiKey))]
    private async Task ClearTmdbApiKeyAsync() =>
        await ClearProviderCredentialAsync(
            "TMDB",
            () => string.IsNullOrWhiteSpace(_savedDraft?.TmdbApiKey),
            () => _settingsRepository.UpdateAsync(
                settings => settings.ApiKeys.TmdbApiKey = string.Empty),
            () =>
            {
                TmdbApiKey = string.Empty;
                if (_savedDraft is not null)
                    _savedDraft = _savedDraft with { TmdbApiKey = string.Empty };
            });

    [RelayCommand(CanExecute = nameof(CanClearOmdbApiKey))]
    private async Task ClearOmdbApiKeyAsync() =>
        await ClearProviderCredentialAsync(
            "OMDb",
            () => string.IsNullOrWhiteSpace(_savedDraft?.OmdbApiKey),
            () => _settingsRepository.UpdateAsync(
                settings => settings.ApiKeys.OmdbApiKey = string.Empty),
            () =>
            {
                OmdbApiKey = string.Empty;
                if (_savedDraft is not null)
                    _savedDraft = _savedDraft with { OmdbApiKey = string.Empty };
            });

    [RelayCommand(CanExecute = nameof(CanClearTvdbApiKey))]
    private async Task ClearTvdbApiKeyAsync() =>
        await ClearProviderCredentialAsync(
            "TVDB",
            () => string.IsNullOrWhiteSpace(_savedDraft?.TvdbApiKey) &&
                string.IsNullOrWhiteSpace(_savedDraft?.TvdbPin),
            () => _settingsRepository.UpdateAsync(settings =>
            {
                settings.ApiKeys.TvdbApiKey = string.Empty;
                settings.ApiKeys.TvdbPin = string.Empty;
            }),
            () =>
            {
                TvdbApiKey = string.Empty;
                TvdbPin = string.Empty;
                if (_savedDraft is not null)
                {
                    _savedDraft = _savedDraft with
                    {
                        TvdbApiKey = string.Empty,
                        TvdbPin = string.Empty
                    };
                }
            });

    [RelayCommand(CanExecute = nameof(CanClearOpenSubtitlesApiKey))]
    private async Task ClearOpenSubtitlesApiKeyAsync() =>
        await ClearProviderCredentialAsync(
            "OpenSubtitles",
            () => string.IsNullOrWhiteSpace(
                _savedDraft?.OpenSubtitlesApiKey),
            () => _settingsRepository.UpdateAsync(
                settings =>
                    settings.ApiKeys.OpenSubtitlesApiKey = string.Empty),
            () =>
            {
                OpenSubtitlesApiKey = string.Empty;
                if (_savedDraft is not null)
                {
                    _savedDraft = _savedDraft with
                    {
                        OpenSubtitlesApiKey = string.Empty
                    };
                }
            });

    [RelayCommand(CanExecute = nameof(CanTestTmdbApiKey))]
    private async Task TestTmdbApiKeyAsync() =>
        await TestProviderKeyAsync(
            "tmdb",
            TmdbApiKey,
            secondaryCredential: null,
            _tmdbTestVersion,
            () => _tmdbTestVersion,
            result =>
            {
                TmdbTestStatus = result.Message ?? string.Empty;
                TmdbTestValidationStatus = result.Status;
            });

    [RelayCommand(CanExecute = nameof(CanTestOmdbApiKey))]
    private async Task TestOmdbApiKeyAsync() =>
        await TestProviderKeyAsync(
            "omdb",
            OmdbApiKey,
            secondaryCredential: null,
            _omdbTestVersion,
            () => _omdbTestVersion,
            result =>
            {
                OmdbTestStatus = result.Message ?? string.Empty;
                OmdbTestValidationStatus = result.Status;
            });

    [RelayCommand(CanExecute = nameof(CanTestTvdbApiKey))]
    private async Task TestTvdbApiKeyAsync() =>
        await TestProviderKeyAsync(
            "tvdb",
            TvdbApiKey,
            TvdbPin,
            _tvdbTestVersion,
            () => _tvdbTestVersion,
            result =>
            {
                TvdbTestStatus = result.Message ?? string.Empty;
                TvdbTestValidationStatus = result.Status;
            });

    [RelayCommand(CanExecute = nameof(CanTestOpenSubtitlesApiKey))]
    private async Task TestOpenSubtitlesApiKeyAsync() =>
        await TestProviderKeyAsync(
            "opensubtitles",
            OpenSubtitlesApiKey,
            secondaryCredential: null,
            _openSubtitlesTestVersion,
            () => _openSubtitlesTestVersion,
            result =>
            {
                OpenSubtitlesTestStatus = result.Message ?? string.Empty;
                OpenSubtitlesTestValidationStatus = result.Status;
            });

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
                UiText.Get("ConfigMemoryCleared"),
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            return;
        }

        SetStatus(
            cleared ? UiText.Get("ConfigCacheCleared") : UiText.Get("ConfigCacheIncomplete"),
            cleared
                ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success
                : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
#if MEDIAMATCH_STORE
    private Task CheckForUpdatesAsync()
    {
        SetStatus(UpdateAvailabilityText);
        return Task.CompletedTask;
    }
#else
    private async Task CheckForUpdatesAsync()
    {
        if (_updateCheckService is null)
        {
            SetStatus(UiText.Get("ConfigNoUpdateService"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            return;
        }

        if (!IsUpdateDownloading)
        {
            IsUpdateAvailable = false;
            UpdateMessage = string.Empty;
        }

        try
        {
            var result = await _updateCheckService.CheckForUpdatesAsync();
            IsUpdateAvailable = result.Status == UpdateCheckStatus.UpdateAvailable || IsUpdateDownloading;

            if (result.Status == UpdateCheckStatus.UpdateAvailable)
            {
                var version = result.LatestVersion ?? UiText.Get("ConfigUnknown");
                _availableVersion = version;
                UpdateMessage = UiText.Format(CanInstallUpdate ? "ConfigUpdateOffer" : "ConfigUpdateDownload", version);
                // A download that runs or is ready has more to say than the offer.
                if (_appUpdater?.State == AppUpdateState.Downloading || _appUpdater?.Version == version)
                    ShowAppUpdate();
                SetStatus(UiText.Format("ConfigUpdateVersion", version), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);
            }
            else if (result.Status == UpdateCheckStatus.UpToDate)
            {
                SetStatus(UiText.Get("ConfigUpToDate"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);
            }
            else
            {
                var message = result.Status == UpdateCheckStatus.Unsupported
                    ? UiText.Get("ConfigUnsupportedUpdates")
                    : UiText.Get("ConfigUpdateUndetermined");
                SetStatus(message, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            }
        }
        catch (Exception)
        {
            SetStatus(UiText.Get("ConfigRetryUpdateLater"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);
        }
    }
#endif

    /// <summary>Downloads the update, cancels the download, or restarts into the finished update.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task InstallUpdateAsync()
    {
        if (_appUpdater is not { IsSupported: true } updater)
            return;

        switch (updater.State)
        {
            case AppUpdateState.Downloading:
                updater.CancelDownload();
                break;
            case AppUpdateState.Ready:
                await RestartToUpdateAsync(updater);
                break;
            default:
                await DownloadUpdateAsync(updater);
                break;
        }
    }

    private async Task DownloadUpdateAsync(IAppUpdater updater)
    {
        try
        {
            await updater.DownloadAsync();
        }
        catch (OperationCanceledException)
        {
            SetStatus(UiText.Get("ConfigUpdateCancelled"));
        }
        catch (Exception)
        {
            // The updater logged the reason. The running version is unchanged.
            UpdateMessage = UiText.Format(
                "ConfigUpdateDownload", _availableVersion ?? UiText.Get("ConfigUnknown"));
            SetStatus(UiText.Get("ConfigUpdateFailed"), SettingsStatusSeverity.Error);
        }
    }

    private async Task RestartToUpdateAsync(IAppUpdater updater)
    {
        try
        {
            var result = await updater.RestartAsync();
            if (result != AppRestartResult.Restarting)
                SetStatus(
                    UiText.Get(result == AppRestartResult.Busy ? "ConfigUpdateBusy" : "ConfigUpdateOtherWindows"),
                    SettingsStatusSeverity.Warning);
        }
        catch (Exception)
        {
            SetStatus(UiText.Get("ConfigUpdateRestartFailed"), SettingsStatusSeverity.Error);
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

    [RelayCommand]
    private Task BrowseFfprobeAsync() => BrowseHelperToolAsync(HelperTool.Ffprobe);

    [RelayCommand]
    private Task BrowseFfmpegAsync() => BrowseHelperToolAsync(HelperTool.Ffmpeg);

    [RelayCommand]
    private Task ClearFfprobeAsync() => SaveHelperToolAsync(HelperTool.Ffprobe, string.Empty);

    [RelayCommand]
    private Task ClearFfmpegAsync() => SaveHelperToolAsync(HelperTool.Ffmpeg, string.Empty);

    [RelayCommand]
    private Task BrowseFpcalcAsync() => BrowseHelperToolAsync(HelperTool.Fpcalc);

    [RelayCommand]
    private Task ClearFpcalcAsync() => SaveHelperToolAsync(HelperTool.Fpcalc, string.Empty);

    [RelayCommand(CanExecute = nameof(CanSaveAcoustIdUserKey))]
    private async Task SaveAcoustIdUserKeyAsync()
    {
        var credential = AcoustIdUserKey.Trim();
        await SaveProviderCredentialAsync(
            "AcoustID",
            () => _settingsRepository.UpdateAsync(
                settings => settings.ApiKeys.AcoustIdUserKey = credential),
            () =>
            {
                _savedAcoustIdUserKey = credential;
                if (AcoustIdUserKey.Trim() == credential)
                    AcoustIdUserKey = credential;
            });
    }

    [RelayCommand(CanExecute = nameof(CanClearAcoustIdUserKey))]
    private async Task ClearAcoustIdUserKeyAsync() =>
        await ClearProviderCredentialAsync(
            "AcoustID",
            () => _savedAcoustIdUserKey.Length == 0,
            () => _settingsRepository.UpdateAsync(
                settings => settings.ApiKeys.AcoustIdUserKey = string.Empty),
            () =>
            {
                _savedAcoustIdUserKey = string.Empty;
                AcoustIdUserKey = string.Empty;
            });

    [RelayCommand]
    private async Task BrowseMusicOutputFolderAsync()
    {
        if (await PickFolderAsync() is { } path)
            await SaveMusicOutputFolderAsync(path);
    }

    [RelayCommand]
    private Task ClearMusicOutputFolderAsync() => SaveMusicOutputFolderAsync(string.Empty);

    internal async Task SaveMusicOutputFolderAsync(string path)
    {
        if (!HasLoadedSettings)
            return;

        try
        {
            await _settingsRepository.UpdateAsync(settings => settings.OutputFolders.MusicRoot = path);
        }
        catch (Exception)
        {
            SetStatus(UiText.Get("ConfigFoldersFailed"), SettingsStatusSeverity.Error);
            return;
        }

        MusicOutputFolder = path;
        SetStatus(UiText.Get("ConfigFoldersSaved"), SettingsStatusSeverity.Success);
    }

    private async Task BrowseHelperToolAsync(HelperTool tool)
    {
        if (await PickProgramAsync() is { } path)
            await SaveHelperToolAsync(tool, path);
    }

    /// <summary>Saves a chosen helper tool after checking that it works; an empty path finds it automatically.</summary>
    internal async Task SaveHelperToolAsync(HelperTool tool, string path)
    {
        if (!HasLoadedSettings || _helperToolRunner is null)
            return;

        var name = HelperToolCheck.GetName(tool);
        if (path.Length > 0 && !await HelperToolCheck.WorksAsync(_helperToolRunner, tool, path))
        {
            SetStatus(UiText.Format("ConfigHelperToolInvalid", name), SettingsStatusSeverity.Error);
            return;
        }

        try
        {
            var saved = new HelperToolSettings();
            await _settingsRepository.UpdateAsync(settings =>
            {
                settings.HelperTools.SetPath(tool, path);
                saved = settings.HelperTools;
            });
            ShowHelperTools(saved);
        }
        catch (Exception)
        {
            SetStatus(UiText.Get("ConfigFileHandlingFailed"), SettingsStatusSeverity.Error);
            return;
        }

        SetStatus(UiText.Format("ConfigHelperToolSaved", name), SettingsStatusSeverity.Success);
    }

    private void ShowHelperTools(HelperToolSettings settings)
    {
        _helperTools?.Apply(settings);
        FfprobePath = settings.FfprobePath;
        FfmpegPath = settings.FfmpegPath;
        FfprobeStatus = DescribeHelperTool(HelperTool.Ffprobe, settings);
        FfmpegStatus = DescribeHelperTool(HelperTool.Ffmpeg, settings);
        FpcalcPath = settings.FpcalcPath;
        FpcalcStatus = DescribeHelperTool(HelperTool.Fpcalc, settings);
    }

    private string DescribeHelperTool(HelperTool tool, HelperToolSettings settings) =>
        _helperTools?.Find(tool) is { } path
            ? UiText.Format("ConfigHelperToolInUse", path)
            : UiText.Get(settings.GetPath(tool).Length > 0
                ? "ConfigHelperToolChoiceMissing"
                : tool is HelperTool.Fpcalc ? "ConfigHelperToolFpcalcNotFound" : "ConfigHelperToolNotFound");

    private static bool IsValidApiKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return true; // Empty is fine — user hasn't set it yet

        var trimmed = key.Trim();
        return trimmed.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');
    }

#if MEDIAMATH_TESTS
    private static Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

    private static Task<string?> PickProgramAsync() => Task.FromResult<string?>(null);
#else
    private static async Task<string?> PickProgramAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add(".exe");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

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
                UiText.Get("ConfigMovie"),
                MovieRenamePattern,
                bindings.Movie,
                MovieOutputFolder),
            FormatRenamePreview(
                UiText.Get("ConfigSeries"),
                SeriesRenamePattern,
                bindings.Series,
                SeriesOutputFolder),
            FormatRenamePreview(
                UiText.Get("ConfigAnime"),
                AnimeRenamePattern,
                bindings.Anime,
                SeriesOutputFolder));
    }

    private bool TryValidateRenamePatterns(
        string movie,
        string series,
        string anime,
        out string? error)
    {
        var bindings = RenamePreviewBindings.Create();
        foreach (var candidate in new[]
        {
            (UiText.Get("ConfigMovie"), movie, bindings.Movie),
            (UiText.Get("ConfigSeries"), series, bindings.Series),
            (UiText.Get("ConfigAnime"), anime, bindings.Anime)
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
            ? UiText.Format(
                "ConfigPatternPreview",
                label,
                string.IsNullOrWhiteSpace(outputFolder) ? UiText.Get("ConfigInPlace") : UiText.Get("ConfigOrganized"),
                FormatPreviewPath(preview, outputFolder))
            : UiText.Format("ConfigPatternError", label, error);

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
            error = UiText.Format("ConfigInvalidPattern", label, ExpressionEditorViewModel.LocalizeDiagnostic(error));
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

        error = UiText.Format("ConfigEmptyPattern", label);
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
        NotifyProviderStateChanged();
    }

    private void QueueAppearancePersistence()
    {
        if (IsLoading ||
            !HasLoadedSettings ||
            _savedDraft is null)
        {
            return;
        }

        var theme = SelectedThemeIndex;
        var fontScale = SelectedFontScaleIndex;
        var animeLanguage = SelectedAnimeTitleLanguageIndex;
        var inputVersion = ++_appearanceInputVersion;
        if (!Enum.IsDefined(typeof(ThemeMode), theme) ||
            !Enum.IsDefined(typeof(FontScale), fontScale) ||
            !Enum.IsDefined(typeof(AnimeTitleLanguage), animeLanguage))
        {
            SetStatus(
                UiText.Get("ConfigInvalidAppearance"),
                SettingsStatusSeverity.Error);
            return;
        }

        var version = ++_appearanceSaveVersion;
        _ = _settingsPersistenceCoordinator.ScheduleAsync(
            SettingsPersistenceScope.Appearance,
            InstantApplyDelay,
            () => PersistAppearanceAsync(
                version,
                inputVersion,
                theme,
                fontScale,
                animeLanguage));
    }

    private async Task PersistAppearanceAsync(
        int version,
        int inputVersion,
        int theme,
        int fontScale,
        int animeLanguage)
    {
        if (version != Volatile.Read(ref _appearanceSaveVersion))
            return;

        try
        {
            await _settingsRepository.UpdateAsync(settings =>
            {
                settings.ThemeMode = (ThemeMode)theme;
                settings.FontScale = (FontScale)fontScale;
                settings.AnimeTitleLanguage =
                    (AnimeTitleLanguage)animeLanguage;
            });
        }
        catch (Exception)
        {
            if (version == Volatile.Read(ref _appearanceSaveVersion))
            {
                SetStatus(
                    UiText.Get("ConfigAppearanceFailed"),
                    SettingsStatusSeverity.Error);
            }
            return;
        }

        if (_savedDraft is not null)
        {
            _savedDraft = _savedDraft with
            {
                SelectedThemeIndex = theme,
                SelectedFontScaleIndex = fontScale,
                SelectedAnimeTitleLanguageIndex = animeLanguage
            };
        }

        if (version == Volatile.Read(ref _appearanceSaveVersion) &&
            inputVersion == Volatile.Read(ref _appearanceInputVersion))
        {
            SetStatus(UiText.Get("ConfigAppearanceSaved"), SettingsStatusSeverity.Success);
        }
    }

    private void QueuePatternPersistence(bool fromNamingStyle = false)
    {
        if (IsLoading ||
            !HasLoadedSettings ||
            _savedDraft is null)
        {
            return;
        }

        var snapshot = (
            MovieRenamePattern,
            SeriesRenamePattern,
            AnimeRenamePattern,
            ActiveNamingStyle);
        var inputVersion = ++_patternInputVersion;
        if (!TryValidateRenamePatterns(
                snapshot.MovieRenamePattern,
                snapshot.SeriesRenamePattern,
                snapshot.AnimeRenamePattern,
                out var error))
        {
            SetStatus(
                UiText.Format("ConfigPatternRejected", error),
                SettingsStatusSeverity.Error);
            return;
        }

        var version = ++_patternSaveVersion;
        _ = _settingsPersistenceCoordinator.ScheduleAsync(
            SettingsPersistenceScope.Patterns,
            InstantApplyDelay,
            () => PersistPatternsAsync(
                version,
                inputVersion,
                snapshot.MovieRenamePattern,
                snapshot.SeriesRenamePattern,
                snapshot.AnimeRenamePattern,
                snapshot.ActiveNamingStyle,
                fromNamingStyle));
    }

    private async Task PersistPatternsAsync(
        int version,
        int inputVersion,
        string movie,
        string series,
        string anime,
        string namingStyle,
        bool fromNamingStyle)
    {
        if (version != Volatile.Read(ref _patternSaveVersion))
            return;

        try
        {
            await _settingsRepository.UpdateAsync(settings =>
            {
                settings.RenamePatterns.MoviePattern = movie;
                settings.RenamePatterns.SeriesPattern = series;
                settings.RenamePatterns.AnimePattern = anime;
                settings.RenamePatterns.NamingStyle = namingStyle;
            });
        }
        catch (Exception)
        {
            if (version == Volatile.Read(ref _patternSaveVersion))
            {
                if (fromNamingStyle)
                    IsNamingStyleMessageOpen = false;
                SetStatus(
                    UiText.Get("ConfigPatternsFailed"),
                    SettingsStatusSeverity.Error);
            }
            return;
        }

        if (_savedDraft is not null)
        {
            _savedDraft = _savedDraft with
            {
                MovieRenamePattern = movie,
                SeriesRenamePattern = series,
                AnimeRenamePattern = anime
            };
        }

        if (version == Volatile.Read(ref _patternSaveVersion) &&
            inputVersion == Volatile.Read(ref _patternInputVersion) &&
            !fromNamingStyle)
            SetStatus(UiText.Get("ConfigPatternsSaved"), SettingsStatusSeverity.Success);
    }

    private void QueueFileHandlingPersistence()
    {
        if (IsLoading || !HasLoadedSettings)
            return;

        var version = ++_fileHandlingSaveVersion;
        var companions = RenameCompanionFiles;
        var removeEmptyFolders = RemoveEmptySourceFolders;
        var savedFiles = new SavedFileSettings
        {
            Nfo = SaveNfoFiles,
            Posters = SavePosters,
            Backgrounds = SaveBackgrounds
        };
        _ = _settingsPersistenceCoordinator.ScheduleAsync(
            SettingsPersistenceScope.FileHandling,
            InstantApplyDelay,
            async () =>
            {
                if (version != Volatile.Read(ref _fileHandlingSaveVersion))
                    return;

                try
                {
                    await _settingsRepository.UpdateAsync(settings =>
                    {
                        settings.RenameCompanionFiles = companions;
                        settings.RemoveEmptySourceFolders = removeEmptyFolders;
                        settings.SavedFiles = savedFiles;
                    });
                }
                catch (Exception)
                {
                    if (version == Volatile.Read(ref _fileHandlingSaveVersion))
                        SetStatus(UiText.Get("ConfigFileHandlingFailed"), SettingsStatusSeverity.Error);
                    return;
                }

                if (version == Volatile.Read(ref _fileHandlingSaveVersion))
                    SetStatus(UiText.Get("ConfigFileHandlingSaved"), SettingsStatusSeverity.Success);
            });
    }

    private void QueueMediaServerRefreshPersistence(bool refresh)
    {
        if (IsLoading || !HasLoadedSettings)
            return;

        var version = ++_mediaServerRefreshSaveVersion;
        _ = _settingsPersistenceCoordinator.ScheduleAsync(
            SettingsPersistenceScope.MediaServers,
            InstantApplyDelay,
            async () =>
            {
                if (version != Volatile.Read(ref _mediaServerRefreshSaveVersion))
                    return;

                try
                {
                    await _settingsRepository.UpdateAsync(
                        settings => settings.RefreshMediaServersAfterRename = refresh);
                }
                catch (Exception)
                {
                    if (version == Volatile.Read(ref _mediaServerRefreshSaveVersion))
                        SetStatus(UiText.Get("ConfigFileHandlingFailed"), SettingsStatusSeverity.Error);
                    return;
                }

                if (version == Volatile.Read(ref _mediaServerRefreshSaveVersion))
                {
                    SetStatus(
                        UiText.Get(refresh ? "ConfigLibraryRefreshOn" : "ConfigLibraryRefreshOff"),
                        SettingsStatusSeverity.Success);
                }
            });
    }

    private void QueueOutputFolderPersistence()
    {
        if (IsLoading ||
            !HasLoadedSettings ||
            _savedDraft is null)
        {
            return;
        }

        var version = ++_outputFolderSaveVersion;
        var movies = MovieOutputFolder;
        var series = SeriesOutputFolder;
        var fromNamingStyle = _applyingNamingStyle;
        _ = _settingsPersistenceCoordinator.ScheduleAsync(
            SettingsPersistenceScope.OutputFolders,
            InstantApplyDelay,
            () => PersistOutputFoldersAsync(
                version,
                movies,
                series,
                fromNamingStyle));
    }

    private async Task PersistOutputFoldersAsync(
        int version,
        string movies,
        string series,
        bool fromNamingStyle)
    {
        if (version != Volatile.Read(ref _outputFolderSaveVersion))
            return;

        try
        {
            await _settingsRepository.UpdateAsync(settings =>
            {
                settings.OutputFolders.MoviesRoot = movies;
                settings.OutputFolders.SeriesRoot = series;
            });
        }
        catch (Exception)
        {
            if (version == Volatile.Read(ref _outputFolderSaveVersion))
            {
                SetStatus(
                    UiText.Get("ConfigFoldersFailed"),
                    SettingsStatusSeverity.Error);
            }
            return;
        }

        if (_savedDraft is not null)
        {
            _savedDraft = _savedDraft with
            {
                MovieOutputFolder = movies,
                SeriesOutputFolder = series
            };
        }

        if (version == Volatile.Read(ref _outputFolderSaveVersion) && !fromNamingStyle)
            SetStatus(UiText.Get("ConfigFoldersSaved"), SettingsStatusSeverity.Success);
    }

    /// <summary>Waits for currently queued instant-apply operations.</summary>
    public Task WaitForPendingSettingsSavesAsync() =>
        _settingsPersistenceCoordinator.FlushAsync();

    private void NotifyProviderStateChanged()
    {
        OnPropertyChanged(nameof(TmdbStatus));
        OnPropertyChanged(nameof(TmdbStatusTone));
        OnPropertyChanged(nameof(TmdbTestPill));
        OnPropertyChanged(nameof(ShowsTmdbStatus));
        OnPropertyChanged(nameof(OmdbStatus));
        OnPropertyChanged(nameof(OmdbStatusTone));
        OnPropertyChanged(nameof(OmdbTestPill));
        OnPropertyChanged(nameof(ShowsOmdbStatus));
        OnPropertyChanged(nameof(TvdbStatus));
        OnPropertyChanged(nameof(TvdbStatusTone));
        OnPropertyChanged(nameof(TvdbTestPill));
        OnPropertyChanged(nameof(ShowsTvdbStatus));
        OnPropertyChanged(nameof(OpenSubtitlesStatus));
        OnPropertyChanged(nameof(OpenSubtitlesStatusTone));
        OnPropertyChanged(nameof(OpenSubtitlesTestPill));
        OnPropertyChanged(nameof(ShowsOpenSubtitlesStatus));
        OnPropertyChanged(nameof(CanClearTmdbApiKey));
        OnPropertyChanged(nameof(CanClearOmdbApiKey));
        OnPropertyChanged(nameof(CanClearTvdbApiKey));
        OnPropertyChanged(nameof(CanClearOpenSubtitlesApiKey));
        OnPropertyChanged(nameof(CanSaveTmdbApiKey));
        OnPropertyChanged(nameof(CanSaveOmdbApiKey));
        OnPropertyChanged(nameof(CanSaveTvdbApiKey));
        OnPropertyChanged(nameof(CanSaveOpenSubtitlesApiKey));
        SaveTmdbApiKeyCommand.NotifyCanExecuteChanged();
        SaveOmdbApiKeyCommand.NotifyCanExecuteChanged();
        SaveTvdbApiKeyCommand.NotifyCanExecuteChanged();
        SaveOpenSubtitlesApiKeyCommand.NotifyCanExecuteChanged();
        ClearTmdbApiKeyCommand.NotifyCanExecuteChanged();
        ClearOmdbApiKeyCommand.NotifyCanExecuteChanged();
        ClearTvdbApiKeyCommand.NotifyCanExecuteChanged();
        ClearOpenSubtitlesApiKeyCommand.NotifyCanExecuteChanged();
    }

    private bool CanSaveProviderCredential(
        string credential,
        string? savedCredential) =>
        HasLoadedSettings &&
        !IsLoading &&
        !IsSavingProvider &&
        !string.IsNullOrWhiteSpace(credential) &&
        IsValidApiKey(credential) &&
        !string.Equals(
            credential.Trim(),
            savedCredential,
            StringComparison.Ordinal);

    private bool CanClearProviderCredential(
        string credential,
        string? savedCredential) =>
        !IsLoading &&
        !IsSavingProvider &&
        (!string.IsNullOrWhiteSpace(credential) ||
         !string.IsNullOrWhiteSpace(savedCredential));

    private async Task SaveProviderCredentialAsync(
        string providerName,
        Func<Task> persist,
        Action updateSavedState)
    {
        if (!HasLoadedSettings || IsSavingProvider)
            return;

        IsSavingProvider = true;
        try
        {
            try
            {
                await persist();
            }
            catch (Exception)
            {
                SetStatus(
                    UiText.Format("ConfigCredentialsFailed", providerName),
                    SettingsStatusSeverity.Error);
                return;
            }

            updateSavedState();
            NotifyProviderStateChanged();
            RefreshCredentialRecoveryNotice();
            ShowWelcomeBanner = false;
            await ApplyProviderSettingsAsync(UiText.Format("ConfigProviderSaved", providerName));
        }
        finally
        {
            IsSavingProvider = false;
        }
    }

    private async Task ClearProviderCredentialAsync(
        string providerName,
        Func<bool> hasNoSavedCredential,
        Func<Task> persist,
        Action updateState)
    {
        if (IsSavingProvider)
            return;

        if (hasNoSavedCredential())
        {
            updateState();
            NotifyProviderStateChanged();
            SetStatus(
                UiText.Format("ConfigUnsavedCleared", providerName),
                SettingsStatusSeverity.Informational);
            return;
        }

        IsSavingProvider = true;
        try
        {
            try
            {
                await persist();
            }
            catch (Exception)
            {
                SetStatus(
                    UiText.Format("ConfigClearFailed", providerName),
                    SettingsStatusSeverity.Error);
                return;
            }

            updateState();
            NotifyProviderStateChanged();
            RefreshCredentialRecoveryNotice();
            await ApplyProviderSettingsAsync(
                UiText.Format("ConfigCredentialsCleared", providerName));
        }
        finally
        {
            IsSavingProvider = false;
        }
    }

    private async Task ApplyProviderSettingsAsync(string successMessage)
    {
        if (_liveSettingsService is null)
        {
            SetStatus(successMessage, SettingsStatusSeverity.Success);
            return;
        }

        try
        {
            await _liveSettingsService.ApplySavedAsync();
            SetStatus(
                UiText.Format("ConfigNextMatch", successMessage),
                SettingsStatusSeverity.Success);
        }
        catch (PersistentCachePurgeException)
        {
            SetStatus(
                UiText.Format("ConfigPersistentCacheFailed", successMessage),
                SettingsStatusSeverity.Warning);
        }
        catch (Exception)
        {
            SetStatus(
                UiText.Format("ConfigRefreshFailed", successMessage),
                SettingsStatusSeverity.Warning);
        }
    }

    /// <summary>Gets the test pill text. A rejected key that was never saved is described by one pill.</summary>
    private static string GetTestPill(ProviderStatusTone keyTone, ProviderStatusTone testTone, string testStatus) =>
        IsRejectedInput(keyTone, testTone) ? UiText.Get("ConfigInvalidKeyNotSaved") : testStatus;

    private static bool IsRejectedInput(ProviderStatusTone keyTone, ProviderStatusTone testTone) =>
        keyTone == ProviderStatusTone.Attention && testTone == ProviderStatusTone.Critical;

    private static string GetProviderStatus(ProviderStatusTone tone) =>
        tone switch
        {
            ProviderStatusTone.Critical => UiText.Get("ConfigInvalidKeyNotSaved"),
            ProviderStatusTone.Success => UiText.Get("ConfigConfigured"),
            ProviderStatusTone.Attention => UiText.Get("ConfigUnsaved"),
            _ => UiText.Get("ConfigOptional")
        };

    private static ProviderStatusTone GetProviderStatusTone(
        string credential,
        string? savedCredential,
        string? secondaryCredential = null,
        string? savedSecondaryCredential = null)
    {
        if (!IsValidApiKey(credential) ||
            !IsValidApiKey(secondaryCredential ?? string.Empty))
        {
            return ProviderStatusTone.Critical;
        }

        var currentMatchesSaved =
            string.Equals(
                credential.Trim(),
                savedCredential,
                StringComparison.Ordinal) &&
            string.Equals(
                (secondaryCredential ?? string.Empty).Trim(),
                savedSecondaryCredential ?? string.Empty,
                StringComparison.Ordinal);
        if (currentMatchesSaved && !string.IsNullOrWhiteSpace(savedCredential))
            return ProviderStatusTone.Success;

        return string.IsNullOrWhiteSpace(credential)
            ? ProviderStatusTone.Neutral
            : ProviderStatusTone.Attention;
    }

    private static ProviderStatusTone GetTestTone(
        ProviderKeyValidationStatus? result,
        string message)
    {
        if (string.IsNullOrEmpty(message))
            return ProviderStatusTone.None;

        return result switch
        {
            ProviderKeyValidationStatus.Valid => ProviderStatusTone.Success,
            ProviderKeyValidationStatus.InvalidKey => ProviderStatusTone.Critical,
            ProviderKeyValidationStatus.Unavailable when string.Equals(
                message,
                UiText.Get("ConfigTesting"),
                StringComparison.Ordinal) => ProviderStatusTone.Busy,
            ProviderKeyValidationStatus.Unavailable => ProviderStatusTone.Caution,
            _ => ProviderStatusTone.Neutral
        };
    }

    private async Task TestProviderKeyAsync(
        string providerId,
        string credential,
        string? secondaryCredential,
        int version,
        Func<int> currentVersion,
        Action<ProviderKeyValidationResult> setResult)
    {
        setResult(new(
            ProviderKeyValidationStatus.Unavailable,
            UiText.Get("ConfigTesting")));
        if (_providerKeyValidator is null)
        {
            setResult(new(
                ProviderKeyValidationStatus.Unavailable,
                UiText.Get("ConfigProviderUnreachable")));
            return;
        }

        try
        {
            var result = await _providerKeyValidator.ValidateAsync(
                providerId,
                credential,
                secondaryCredential);
            if (version != currentVersion())
                return;

            setResult(new(
                result.Status,
                result.Message switch
                {
                    "Enter a key to test." => UiText.Get("ConfigEnterKey"),
                    "Provider is not supported." => UiText.Get("ConfigUnsupportedProvider"),
                    "Valid" => UiText.Get("ConfigValid"),
                    "Invalid key" => UiText.Get("ConfigInvalidKey"),
                    "Couldn't reach provider" => UiText.Get("ConfigProviderUnreachable"),
                    null => result.Status switch
                    {
                        ProviderKeyValidationStatus.Valid => UiText.Get("ConfigValid"),
                        ProviderKeyValidationStatus.InvalidKey => UiText.Get("ConfigInvalidKey"),
                        _ => UiText.Get("ConfigProviderUnreachable")
                    },
                    _ => result.Message
                }));
        }
        catch (Exception)
        {
            if (version == currentVersion())
            {
                setResult(new(
                    ProviderKeyValidationStatus.Unavailable,
                    UiText.Get("ConfigProviderUnreachable")));
            }
        }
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
                new("tvmaze", "TVmaze", UiText.Get("ConfigTvMatching"), "SettingsTvmazeReady"),
                new("wikidata", "Wikidata", UiText.Get("ConfigMovieMatching"), "SettingsWikidataReady")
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
                        UiText.Get("ConfigMetadata"),
                    var kinds when (kinds & MediaKinds.Movie) != 0 =>
                        UiText.Get("ConfigMovieMatching"),
                    MediaKinds.Anime => UiText.Get("ConfigAnimeMatching"),
                    _ => UiText.Get("ConfigTvMatching")
                },
                $"Settings{new string(provider.Id.Where(char.IsLetterOrDigit).ToArray())}Ready"))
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
    /// Applies the font scale to every screen through the shared type scale resources.
    /// </summary>
    public static void ApplyFontScale(FontScale fontScale)
    {
#if !MEDIAMATH_TESTS
        TypeRampResources.Apply(fontScale);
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
public sealed partial class ProviderReadySettings(
    string id,
    string displayName,
    string description,
    string automationId) : ObservableObject
{
    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public string Description { get; } = description;
    public string AutomationId { get; } = automationId;

    /// <summary>Gets or sets the outcome of this provider's last lookup.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(StatusTone), nameof(AutomationName))]
    public partial ProviderHealth Health { get; set; } = ProviderHealth.Healthy;

    /// <summary>Gets the failure of the last lookup, or that no key is needed.</summary>
    public string Status => Health switch
    {
        { IsFailed: false } => UiText.Get("ConfigNoKeyRequired"),
        { TimedOut: true } => UiText.Get("ConfigLookupTimedOut"),
        { StatusCode: { } code } => UiText.Format("ConfigLookupFailedHttp", (int)code),
        _ => UiText.Get("ConfigLookupFailed")
    };

    public ProviderStatusTone StatusTone => Health.IsFailed ? ProviderStatusTone.Caution : ProviderStatusTone.Neutral;

    public string AutomationName => UiText.Format("ConfigProviderStatusName", DisplayName, Status);
}
