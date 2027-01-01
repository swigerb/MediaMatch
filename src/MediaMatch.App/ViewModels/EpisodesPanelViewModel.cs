using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the Episodes browser panel — search a series and list all episodes.
/// </summary>
public partial class EpisodesPanelViewModel
    : ViewModelBase, IHomePanelStatusProvider
{
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private IReadOnlyList<EpisodeDatasource> _datasources = [];
    private readonly ILiveProviderConfiguration? _providerConfiguration;
    private readonly AniDbConfiguration? _aniDbConfiguration;
    private readonly ILogger<EpisodesPanelViewModel> _logger;
    private readonly SynchronizationContext? _synchronizationContext;
    private Func<IReadOnlyList<string>>? _loadedFilesProvider;
    private CancellationTokenSource? _searchCancellation;
    private EpisodeDatasource? _candidateDatasource;
    private int _operationId;
    private string? _selectedProviderName;
    private SearchResult? _selectedSeries;
    private SeriesInfo? _selectedSeriesInfo;
    private bool _isListeningForConfiguration;

    /// <summary>Gets the collection of episodes returned by search.</summary>
    public ObservableCollection<Episode> Episodes { get; } = [];

    /// <summary>Gets the episodes grouped by season for display.</summary>
    public ObservableCollection<EpisodeSeasonGroup> EpisodeGroups { get; } = [];

    /// <summary>Gets selectable candidates returned by an ambiguous search.</summary>
    public ObservableCollection<SeriesCandidate> Candidates { get; } = [];

    /// <summary>Gets or sets the series search query text.</summary>
    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected data source index.</summary>
    [ObservableProperty]
    public partial int SelectedDatasourceIndex { get; set; }

    /// <summary>Gets or sets the selected season filter index.</summary>
    [ObservableProperty]
    public partial int SelectedSeasonIndex { get; set; }

    /// <summary>Gets or sets the selected episode ordering index.</summary>
    [ObservableProperty]
    public partial int SelectedOrderIndex { get; set; }

    /// <summary>Gets or sets the selected language index.</summary>
    [ObservableProperty]
    public partial int SelectedLanguageIndex { get; set; }

    /// <summary>Gets or sets a value indicating whether a search is in progress.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    /// <summary>Gets or sets the status message displayed in the panel.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Gets or sets the breadcrumb navigation text.</summary>
    [ObservableProperty]
    public partial string BreadcrumbText { get; set; } = string.Empty;

    /// <summary>Gets the available data source labels.</summary>
    public string[] DatasourceOptions { get; private set; } = [];

    /// <summary>Gets the available season filter labels.</summary>
    public string[] SeasonOptions { get; } =
    [
        UiText.Get("PanelAllSeasons"),
        UiText.Format("PanelSeason", 1),
        UiText.Format("PanelSeason", 2),
        UiText.Format("PanelSeason", 3),
        UiText.Get("PanelSpecials")
    ];

    /// <summary>Gets the available episode ordering labels.</summary>
    public string[] OrderOptions { get; } = [UiText.Get("PanelAirdate"), "DVD", UiText.Get("PanelAbsolute")];

    /// <summary>Gets the available language labels.</summary>
    public string[] LanguageOptions { get; } =
    [
        UiText.Get("PanelEnglish"), UiText.Get("PanelJapanese"), UiText.Get("PanelGerman"),
        UiText.Get("PanelFrench"), UiText.Get("PanelSpanish")
    ];

    /// <summary>Gets a value indicating whether any episodes have been loaded.</summary>
    public bool HasEpisodes => Episodes.Count > 0;

    public bool ShowEpisodeActions => HasEpisodes || HasMissingResults;

    /// <summary>Gets a value indicating whether no episodes are loaded and no search is running.</summary>
    public bool HasNoEpisodes => Episodes.Count == 0 && !IsSearching;

    /// <summary>Gets whether the selected provider supports localized episode titles.</summary>
    public bool IsLanguageSelectionEnabled
    {
        get
        {
            if (SelectedDatasourceIndex < 0 ||
                SelectedDatasourceIndex >= _datasources.Count)
                return true;

            return _datasources[SelectedDatasourceIndex].Provider is not
                       IEpisodeProviderCapabilities capabilities ||
                   capabilities.SupportsLocalizedEpisodeTitles;
        }
    }

    public bool IsLanguageSelectionDisabled => !IsLanguageSelectionEnabled;

    public string LanguageSelectionExplanation =>
        UiText.Get("PanelTvmazeLanguage");

    public string LanguageSelectionTooltip =>
        IsLanguageSelectionEnabled
            ? string.Empty
            : LanguageSelectionExplanation;

    public int SelectedEpisodeCount =>
        EpisodeGroups.Sum(group => group.Episodes.Count(item => item.IsSelected));

    public string EpisodeSelectionSummary =>
        HasMissingResults ? string.Empty
        : SelectedEpisodeCount == 1
            ? UiText.Get("PanelOneEpisodeSelected")
            : UiText.Format("PanelEpisodesSelected", SelectedEpisodeCount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeriesThumbnail))]
    public partial string SelectedSeriesThumbnailUrl { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedSeriesTitle { get; private set; } = string.Empty;

    public bool HasSeriesThumbnail =>
        !string.IsNullOrWhiteSpace(SelectedSeriesThumbnailUrl);

    /// <summary>Gets a value indicating whether candidate cards are available.</summary>
    public bool HasCandidates => Candidates.Count > 0;

    /// <summary>Gets a value indicating whether the default empty state should be shown.</summary>
    public bool ShowEmptyState =>
        Episodes.Count == 0 && Candidates.Count == 0 && !HasMissingResults && !IsSearching;

    public string ShellStatusMessage =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? Candidates.Count > 0
                ? UiText.Get("PanelSelectSeries")
                : Episodes.Count > 0
                    ? UiText.Get("PanelEpisodesReady")
                    : UiText.Get("PanelSearchSeries")
            : StatusMessage;

    public string ShellStatusMetrics
    {
        get
        {
            var datasource = SelectedDatasourceIndex >= 0 &&
                             SelectedDatasourceIndex < DatasourceOptions.Length
                ? DatasourceOptions[SelectedDatasourceIndex]
                : UiText.Get("PanelNoDatasource");
            var count = HasMissingResults
                ? UiText.Get("PanelMissingTitle")
                : Episodes.Count > 0
                ? UiText.Format("PanelEpisodeCount", Episodes.Count)
                : UiText.Format("PanelCandidateCount", Candidates.Count);
            return $"{count} | {datasource}";
        }
    }

    public bool ShellHasLoadedItems => Episodes.Count > 0 || Candidates.Count > 0 || HasMissingResults;

    public bool ShellIsBusy => IsSearching;

    /// <summary>Occurs when the user explicitly requests the Rename mode handoff.</summary>
    public event EventHandler<EpisodesRenameHandoffEventArgs>? RenameHandoffRequested;

    /// <summary>
    /// Initializes a new instance of the <see cref="EpisodesPanelViewModel"/> class for design-time use.
    /// </summary>
    public EpisodesPanelViewModel()
        : this(Array.Empty<IEpisodeProvider>(), null, null, null) { }

    /// <summary>
    /// Initializes a provider-only instance for compatibility and design-time tests.
    /// </summary>
    public EpisodesPanelViewModel(IEpisodeProvider? episodeProvider, ILogger<EpisodesPanelViewModel>? logger)
        : this(
            episodeProvider is null
                ? Array.Empty<IEpisodeProvider>()
                : new[] { episodeProvider },
            null,
            null,
            logger)
    {
    }

    /// <summary>Initializes the production episode browser with all registered providers.</summary>
    public EpisodesPanelViewModel(
        IEnumerable<IEpisodeProvider> episodeProviders,
        ILiveProviderConfiguration? providerConfiguration,
        AniDbConfiguration? aniDbConfiguration,
        ILogger<EpisodesPanelViewModel>? logger,
        ISettingsRepository? settings = null)
    {
        ArgumentNullException.ThrowIfNull(episodeProviders);
        _logger = logger ?? NullLogger<EpisodesPanelViewModel>.Instance;
        _settings = settings;
        _providerConfiguration = providerConfiguration;
        _aniDbConfiguration = aniDbConfiguration;
        _episodeProviders = episodeProviders.ToArray();
        _synchronizationContext = SynchronizationContext.Current;
        AttachToLiveConfiguration();

        Episodes.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasEpisodes));
            OnPropertyChanged(nameof(ShowEpisodeActions));
            OnPropertyChanged(nameof(HasNoEpisodes));
            OnPropertyChanged(nameof(ShowEmptyState));
            CopyEpisodeListCommand.NotifyCanExecuteChanged();
            SendToRenameCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(SelectedEpisodeCount));
            OnPropertyChanged(nameof(EpisodeSelectionSummary));
        };
        Candidates.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasCandidates));
            OnPropertyChanged(nameof(HasNoEpisodes));
            OnPropertyChanged(nameof(ShowEmptyState));
        };
        EpisodeGroups.CollectionChanged += (_, _) =>
        {
            if (!_populatingGroups)
                RebuildEpisodeGrid();
        };
    }

    /// <summary>Refreshes configured episode datasources while preserving a valid selection.</summary>
    public void RefreshDatasourceOptions()
    {
        var selectedProviderId = SelectedDatasourceIndex >= 0 &&
                                 SelectedDatasourceIndex < _datasources.Count
            ? _datasources[SelectedDatasourceIndex].ProviderId
            : null;

        _datasources = BuildDatasources(
            _episodeProviders,
            _providerConfiguration,
            _aniDbConfiguration);
        DatasourceOptions = _datasources
            .Select(datasource => datasource.Label)
            .ToArray();
        OnPropertyChanged(nameof(DatasourceOptions));

        var preservedIndex = -1;
        if (selectedProviderId is not null)
        {
            for (var index = 0; index < _datasources.Count; index++)
            {
                if (string.Equals(
                        _datasources[index].ProviderId,
                        selectedProviderId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    preservedIndex = index;
                    break;
                }
            }
        }
        SelectedDatasourceIndex = preservedIndex >= 0
            ? preservedIndex
            : DatasourceOptions.Length > 0 ? 0 : -1;
        OnPropertyChanged(nameof(IsLanguageSelectionEnabled));
        OnPropertyChanged(nameof(IsLanguageSelectionDisabled));
        OnPropertyChanged(nameof(LanguageSelectionTooltip));
        OnPropertyChanged(nameof(ShellStatusMetrics));
    }

    private void ProviderConfiguration_ConfigurationApplied(object? sender, EventArgs e)
    {
        if (!_isListeningForConfiguration)
            return;

        if (_synchronizationContext is null)
        {
            RefreshDatasourceOptions();
            return;
        }

        _synchronizationContext.Post(_ =>
        {
            if (_isListeningForConfiguration)
                RefreshDatasourceOptions();
        }, null);
    }

    /// <summary>Starts tracking live provider configuration while this view model is active.</summary>
    public void AttachToLiveConfiguration()
    {
        if (_isListeningForConfiguration)
            return;

        _isListeningForConfiguration = true;
        if (_providerConfiguration is not null)
            _providerConfiguration.ConfigurationApplied += ProviderConfiguration_ConfigurationApplied;
        RefreshDatasourceOptions();
    }

    /// <summary>Stops tracking live provider configuration while this view model is inactive.</summary>
    public void DetachFromLiveConfiguration()
    {
        if (!_isListeningForConfiguration)
            return;

        _isListeningForConfiguration = false;
        if (_providerConfiguration is not null)
            _providerConfiguration.ConfigurationApplied -= ProviderConfiguration_ConfigurationApplied;
    }

    /// <summary>Creates the view model from the production host service provider.</summary>
    public static EpisodesPanelViewModel Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var viewModel = new EpisodesPanelViewModel(
            services.GetServices<IEpisodeProvider>(),
            services.GetRequiredService<ILiveProviderConfiguration>(),
            services.GetRequiredService<AniDbConfiguration>(),
            services.GetRequiredService<ILogger<EpisodesPanelViewModel>>(),
            services.GetService<ISettingsRepository>());
        viewModel.ConfigureMissingEpisodes(
            services.GetService<IMissingEpisodesService>(),
            services.GetService<MediaFileDiscovery>(),
            services.GetService<IFolderPickerService>());
        return viewModel;
    }

    internal EpisodesPanelSelections CaptureSelections() =>
        new(
            SelectedDatasourceIndex,
            SelectedSeasonIndex,
            SelectedOrderIndex,
            SelectedLanguageIndex);

    internal void RestoreSelections(EpisodesPanelSelections selections)
    {
        SelectedDatasourceIndex = selections.Datasource;
        SelectedSeasonIndex = selections.Season;
        SelectedOrderIndex = selections.Order;
        SelectedLanguageIndex = selections.Language;
    }

    partial void OnIsSearchingChanged(bool value)
    {
        OnPropertyChanged(nameof(HasNoEpisodes));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    partial void OnSelectedDatasourceIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsLanguageSelectionEnabled));
        OnPropertyChanged(nameof(IsLanguageSelectionDisabled));
        OnPropertyChanged(nameof(LanguageSelectionExplanation));
        OnPropertyChanged(nameof(LanguageSelectionTooltip));
    }

    /// <summary>Configures the on-disk file list used to guard the Rename handoff.</summary>
    public void SetLoadedFilesProvider(Func<IReadOnlyList<string>> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _loadedFilesProvider = provider;
        NotifyLoadedFilesChanged();
    }

    /// <summary>Refreshes command availability after Home's loaded-file collection changes.</summary>
    public void NotifyLoadedFilesChanged() =>
        SendToRenameCommand.NotifyCanExecuteChanged();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task FindAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;

        if (SelectedDatasourceIndex < 0 ||
            SelectedDatasourceIndex >= _datasources.Count)
        {
            StatusMessage = UiText.Get("PanelChooseDatasource");
            return;
        }

        if (SelectedOrderIndex < (int)SortOrder.Airdate ||
            SelectedOrderIndex > (int)SortOrder.AbsoluteNumber)
        {
            StatusMessage = UiText.Get("PanelChooseEpisodeOrder");
            return;
        }

        var operationId = BeginOperation();
        var cancellationToken = _searchCancellation!.Token;
        var query = SearchQuery.Trim();
        IsSearching = true;
        Episodes.Clear();
        EpisodeGroups.Clear();
        Candidates.Clear();
        _candidateDatasource = null;
        ClearSelectedSeriesContext();
        StatusMessage = UiText.Format("PanelSearching", query);

        try
        {
            var datasource = _datasources[SelectedDatasourceIndex];
            if (!IsProviderConfigured(
                    datasource.Provider,
                    _providerConfiguration,
                    _aniDbConfiguration))
            {
                StatusMessage =
                    UiText.Format("PanelDatasourceRemoved", datasource.Label);
                return;
            }

            if (datasource.Provider is IAniDbProvider aniDbProvider)
            {
                await FindAniDbAsync(aniDbProvider, operationId, cancellationToken);
                return;
            }

            var results = await datasource.Provider.SearchAsync(query, cancellationToken);
            if (!IsCurrentOperation(operationId, cancellationToken))
                return;

            if (results.Count == 0)
            {
                StatusMessage = UiText.Get("PanelNoResults");
                return;
            }

            if (results.Count > 1)
            {
                _candidateDatasource = datasource;
                await PopulateCandidatesAsync(
                    datasource.Provider,
                    results,
                    operationId,
                    cancellationToken);
                if (!IsCurrentOperation(operationId, cancellationToken))
                    return;

                StatusMessage =
                    UiText.Format("PanelSeriesFound", results.Count);
                return;
            }

            await LoadEpisodesAsync(
                datasource,
                results[0],
                results[0].Details,
                operationId,
                cancellationToken);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (IsCurrentOperation(operationId, cancellationToken))
            {
                _logger.LogError(ex, "Episode search failed for {Query}", query);
                StatusMessage = UiText.Format("PanelSearchError", FailureText.Describe(ex));
            }
        }
        finally
        {
            if (operationId == _operationId)
                IsSearching = false;
        }
    }

    [RelayCommand]
    private async Task SelectSeriesAsync(SeriesCandidate? candidate)
    {
        if (candidate is null || _candidateDatasource is null)
            return;

        var operationId = BeginOperation();
        var cancellationToken = _searchCancellation!.Token;
        IsSearching = true;
        Episodes.Clear();
        EpisodeGroups.Clear();
        Candidates.Clear();
        StatusMessage = UiText.Format("PanelLoadingEpisodes", candidate.Title);

        try
        {
            await LoadEpisodesAsync(
                _candidateDatasource,
                candidate.Result,
                candidate.SeriesInfo,
                operationId,
                cancellationToken);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Episode load failed for {SeriesName}",
                candidate.Title);
            if (IsCurrentOperation(operationId, cancellationToken))
                StatusMessage = UiText.Format("PanelEpisodeError", FailureText.Describe(ex));
        }
        finally
        {
            if (operationId == _operationId)
                IsSearching = false;
        }
    }

    private bool CanCopyEpisodeList => HasEpisodes || HasMissingResults;

    [RelayCommand(CanExecute = nameof(CanCopyEpisodeList))]
    private void CopyEpisodeList()
    {
        if (HasMissingResults)
        {
            CopyTextToClipboard(FormatMissingList());
            StatusMessage = UiText.Get("PanelEpisodesCopied");
            return;
        }

        if (Episodes.Count == 0)
            return;

        var text = FormatEpisodeList(EpisodeGroups);
        CopyTextToClipboard(text);
        StatusMessage = UiText.Get("PanelEpisodesCopied");
    }

    [RelayCommand(CanExecute = nameof(CanSendToRename))]
    private void SendToRename()
    {
        var loadedFiles = GetRealLoadedFiles();
        if (loadedFiles.Count == 0)
        {
            StatusMessage =
                UiText.Get("PanelAddRenameFile");
            return;
        }

        var selectedEpisodes = GetSelectedEpisodes();
        if (selectedEpisodes.Count == 0)
        {
            StatusMessage = UiText.Get("PanelSelectEpisode");
            return;
        }

        RenameHandoffRequested?.Invoke(
            this,
            new EpisodesRenameHandoffEventArgs(
                loadedFiles,
                _selectedProviderName!,
                _selectedSeries!,
                _selectedSeriesInfo!,
                selectedEpisodes));
    }

    private bool CanSendToRename =>
        _selectedProviderName is not null &&
        _selectedSeries is not null &&
        _selectedSeriesInfo is not null &&
        SelectedEpisodeCount > 0 &&
        GetRealLoadedFiles().Count > 0;

    private async Task FindAniDbAsync(
        IAniDbProvider provider,
        int operationId,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(SearchQuery.Trim(), out var animeId) || animeId <= 0)
        {
            StatusMessage =
                UiText.Get("PanelAniDbId");
            return;
        }

        var episodes = await provider.GetAnimeEpisodesAsync(
            animeId,
            cancellationToken);
        if (!IsCurrentOperation(operationId, cancellationToken))
            return;

        var info = await GetSeriesInfoAsync(
            provider,
            animeId,
            cancellationToken);
        if (!IsCurrentOperation(operationId, cancellationToken))
            return;

        BreadcrumbText = $"AniDB > {animeId}";
        PopulateEpisodes(episodes);
        SetSelectedSeriesContext(
            provider.Name,
            new SearchResult(
                episodes.FirstOrDefault()?.SeriesName ??
                    info.Name,
                animeId),
            info);
    }

    private async Task PopulateCandidatesAsync(
        IEpisodeProvider provider,
        IReadOnlyList<SearchResult> results,
        int operationId,
        CancellationToken cancellationToken)
    {
        var candidates = new List<SeriesCandidate>(results.Count);
        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SeriesInfo? info = null;
            try
            {
                info = result.Details ?? await provider.GetSeriesInfoAsync(
                    result,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (
                cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Unable to load candidate details for {SeriesId}",
                    result.StableId);
            }

            if (!IsCurrentOperation(operationId, cancellationToken))
                return;

            candidates.Add(new SeriesCandidate(result, info));
        }

        foreach (var candidate in candidates)
            Candidates.Add(candidate);
    }

    private async Task LoadEpisodesAsync(
        EpisodeDatasource datasource,
        SearchResult selected,
        SeriesInfo? info,
        int operationId,
        CancellationToken cancellationToken)
    {
        var episodes = await datasource.Provider.GetEpisodesAsync(
            selected,
            (SortOrder)SelectedOrderIndex,
            cancellationToken);
        if (!IsCurrentOperation(operationId, cancellationToken))
            return;

        info ??= await GetSeriesInfoAsync(
            datasource.Provider,
            selected,
            cancellationToken);
        if (!IsCurrentOperation(operationId, cancellationToken))
            return;

        BreadcrumbText = UiText.Format("PanelSeriesBreadcrumb", selected.Name);
        PopulateEpisodes(episodes);
        SetSelectedSeriesContext(
            datasource.Provider.Name,
            selected,
            info);
    }

    private async Task<SeriesInfo> GetSeriesInfoAsync(
        IEpisodeProvider provider,
        SearchResult selected,
        CancellationToken cancellationToken)
    {
        try
        {
            return await provider.GetSeriesInfoAsync(
                selected,
                cancellationToken);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Unable to load selected series details for {SeriesId}",
                selected.StableId);
            return new SeriesInfo(
                selected.Name,
                selected.StableId,
                null,
                null,
                null,
                null,
                null,
                [],
                ExternalIds: selected.ExternalIds);
        }
    }

    private async Task<SeriesInfo> GetSeriesInfoAsync(
        IAniDbProvider provider,
        int animeId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await provider.GetAnimeInfoAsync(
                animeId,
                cancellationToken);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Unable to load selected AniDB series details for {AnimeId}",
                animeId);
            return new SeriesInfo(
                $"AniDB {animeId}",
                animeId.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                null,
                null,
                null,
                null,
                null,
                []);
        }
    }

    private void PopulateEpisodes(IEnumerable<Episode> episodes)
    {
        var filtered = episodes
            .Where(IsInSelectedSeason)
            .OrderBy(episode => episode.Season)
            .ThenBy(episode => episode.EpisodeNumber)
            .ThenBy(episode => episode.EndEpisode ?? episode.EpisodeNumber)
            .ThenBy(episode => episode.AirDate ?? new SimpleDate(9999, 12, 31))
            .ThenBy(episode => episode.Title, StringComparer.Ordinal)
            .ToList();
        // Build one flat presentation view, not one intermediate view per season.
        _populatingGroups = true;
        try
        {
            EpisodeGroups.Clear();
            foreach (var group in filtered.GroupBy(episode => episode.Season))
            {
                EpisodeGroups.Add(new EpisodeSeasonGroup(
                    SeasonLabel(group.Key),
                    group.Select(episode => new EpisodeListItem(
                            episode,
                            NotifyEpisodeSelectionChanged))
                        .ToList()
                        .AsReadOnly())
                {
                    ExportTitle = group.Key == 0 ? "Specials" : $"Season {group.Key}"
                });
            }
        }
        finally
        {
            _populatingGroups = false;
            RebuildEpisodeGrid();
        }

        foreach (var episode in filtered)
            Episodes.Add(episode);

        StatusMessage = filtered.Count == 0
            ? UiText.Get("PanelSeasonEmpty")
            : UiText.Format("PanelEpisodesFound", filtered.Count);
    }

    private bool IsInSelectedSeason(Episode episode) =>
        SelectedSeasonIndex switch
        {
            0 => true,
            1 => episode.Season == 1,
            2 => episode.Season == 2,
            3 => episode.Season == 3,
            4 => episode.Season == 0,
            _ => false
        };

    private int BeginOperation()
    {
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        ClearMissing();
        return Interlocked.Increment(ref _operationId);
    }

    private bool IsCurrentOperation(
        int operationId,
        CancellationToken cancellationToken) =>
        operationId == _operationId && !cancellationToken.IsCancellationRequested;

    protected void SetSelectedSeriesContext(
        string providerName,
        SearchResult series,
        SeriesInfo seriesInfo)
    {
        _selectedProviderName = providerName;
        _selectedSeries = series;
        _selectedSeriesInfo = seriesInfo;
        SelectedSeriesTitle = seriesInfo.Name;
        SelectedSeriesThumbnailUrl = seriesInfo.PosterUrl ?? series.PosterUrl ?? string.Empty;
        SendToRenameCommand.NotifyCanExecuteChanged();
    }

    private void ClearSelectedSeriesContext()
    {
        _selectedProviderName = null;
        _selectedSeries = null;
        _selectedSeriesInfo = null;
        SelectedSeriesTitle = string.Empty;
        SelectedSeriesThumbnailUrl = string.Empty;
        SendToRenameCommand.NotifyCanExecuteChanged();
    }

    private IReadOnlyList<Episode> GetSelectedEpisodes() =>
        EpisodeGroups
            .SelectMany(group => group.Episodes)
            .Where(item => item.IsSelected)
            .Select(item => item.Episode)
            .ToArray();

    private void NotifyEpisodeSelectionChanged()
    {
        if (_selectingVisible)
            return;

        OnPropertyChanged(nameof(SelectedEpisodeCount));
        OnPropertyChanged(nameof(EpisodeSelectionSummary));
        SendToRenameCommand.NotifyCanExecuteChanged();
    }

    private IReadOnlyList<string> GetRealLoadedFiles()
    {
        var loadedFiles = _loadedFilesProvider?.Invoke() ?? [];
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        return loadedFiles
            .Where(path =>
                !string.IsNullOrWhiteSpace(path) &&
                File.Exists(path))
            .Distinct(comparer)
            .ToArray();
    }

    internal static string FormatEpisodeList(
        IEnumerable<EpisodeSeasonGroup> groups)
    {
        var lines = new List<string>();
        foreach (var group in groups)
        {
            if (lines.Count > 0)
                lines.Add(string.Empty);
            lines.Add(group.ExportTitle);
            lines.AddRange(group.Episodes.Select(episode =>
            {
                var parts = new List<string> { episode.Code, episode.Episode.Title };
                if (!string.IsNullOrWhiteSpace(episode.AirDateText))
                    parts.Add(episode.AirDateText);
                return string.Join(" - ", parts);
            }));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Copies episode text using the platform clipboard.</summary>
    internal virtual void CopyTextToClipboard(string text)
    {
#if !MEDIAMATH_TESTS
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
#endif
    }

    private static IReadOnlyList<EpisodeDatasource> BuildDatasources(
        IEnumerable<IEpisodeProvider> providers,
        ILiveProviderConfiguration? providerConfiguration,
        AniDbConfiguration? aniDbConfiguration)
    {
        var datasources = new List<EpisodeDatasource>();
        foreach (var provider in providers)
        {
            var providerId = (provider as IProviderIdentity)?.ProviderId;
            if (!IsProviderConfigured(
                    provider,
                    providerConfiguration,
                    aniDbConfiguration) ||
                datasources.Any(item =>
                    string.Equals(
                        item.ProviderId,
                        providerId,
                        StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            datasources.Add(new EpisodeDatasource(provider, providerId!, providerId switch
            {
                "tmdb" => "TheMovieDB",
                "tvdb" => "TheTVDB",
                "tvmaze" => "TVmaze",
                "anidb" => "AniDB",
                _ => provider.Name
            }));
        }

        return datasources;
    }

    private static bool IsProviderConfigured(
        IEpisodeProvider provider,
        ILiveProviderConfiguration? providerConfiguration,
        AniDbConfiguration? aniDbConfiguration) =>
        (provider as IProviderIdentity)?.ProviderId switch
        {
            "tmdb" => !string.IsNullOrWhiteSpace(
                providerConfiguration?.Current.ApiKeys.TmdbApiKey),
            "tvdb" => !string.IsNullOrWhiteSpace(
                providerConfiguration?.Current.ApiKeys.TvdbApiKey),
            "omdb" => provider is IConfiguredMetadataProvider
            {
                IsConfigured: true
            },
            "tvmaze" => provider is IConfiguredMetadataProvider
            {
                IsConfigured: true
            },
            "anidb" => provider is IAniDbProvider &&
                !string.IsNullOrWhiteSpace(aniDbConfiguration?.ClientName),
            _ => false
        };

    private sealed record EpisodeDatasource(
        IEpisodeProvider Provider,
        string ProviderId,
        string Label);
}

internal readonly record struct EpisodesPanelSelections(
    int Datasource,
    int Season,
    int Order,
    int Language);

/// <summary>Provider-backed candidate card data.</summary>
public sealed class SeriesCandidate
{
    internal SeriesCandidate(SearchResult result, SeriesInfo? info)
    {
        Result = result;
        info ??= result.Details;
        SeriesInfo = info;
        Title = Clean(info?.Name) ?? result.Name;
        PremiereYear = info?.StartDate?.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Network = Clean(info?.Network);
        Country = Clean(info?.Country);
        Status = Clean(info?.Status) ?? Clean(result.Status);
        EpisodeCount = info?.EpisodeCount;
        MetadataSummary = FormatMetadata(Clean(info?.YearRange) ?? Clean(result.YearRange) ?? PremiereYear);
        var accessibleSummary = FormatMetadata(PremiereYear);
        AutomationName = UiText.Format("PanelLoadEpisodes", Title) +
            (accessibleSummary.Length == 0 ? string.Empty : $", {accessibleSummary}");
        ThumbnailUrl = Clean(info?.PosterUrl) ?? Clean(result.PosterUrl);
        Plot = Clean(info?.Overview) ?? string.Empty;
        ProviderLabel = UiText.Format("EpisodeProviderLabel", result.StableId);

        var details = new List<string>();
        if ((Clean(info?.MediaType) ?? Clean(result.MediaType)) is { } type)
            details.Add(type);
        if (Clean(info?.Language) is { } language)
            details.Add(language);
        if (info?.SeasonCount is > 0)
            details.Add(UiText.Format("EpisodeSeasonCount", info.SeasonCount));
        if (info?.Runtime is > 0)
            details.Add(UiText.Format("EpisodeMinutes", info.Runtime));
        if (info?.Rating is { } rating)
            details.Add(UiText.Format("EpisodeRatingLabel", rating));
        if (info?.Votes is { } votes)
            details.Add(UiText.Format("EpisodeVoteCount", votes));
        if (info?.Genres is { Count: > 0 } genres)
        {
            var genreText = string.Join(", ", genres.Select(Clean).Where(genre => genre is not null));
            if (genreText.Length > 0)
                details.Add(genreText);
        }
        DetailsSummary = string.Join(" · ", details);
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), "N/A", StringComparison.OrdinalIgnoreCase)
            ? null
            : value.Trim();

    internal SearchResult Result { get; }
    internal SeriesInfo? SeriesInfo { get; }

    public string Title { get; }
    public string? PremiereYear { get; }
    public string? Network { get; }
    public string? Country { get; }
    public string? Status { get; }
    public int? EpisodeCount { get; }
    public string? ThumbnailUrl { get; }
    public string DetailsSummary { get; }
    public string ProviderLabel { get; }
    public string Plot { get; }
    public bool HasMetadata => MetadataSummary.Length > 0;
    public bool HasDetails => DetailsSummary.Length > 0;
    public bool HasPlot => Plot.Length > 0;
    public string AutomationHelp => string.Join(". ", new[] { DetailsSummary, Plot, ProviderLabel }
        .Where(value => value.Length > 0));

    public string MetadataSummary { get; }
    public string AutomationName { get; }

    private string FormatMetadata(string? year)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(year))
            parts.Add(year);
        if (!string.IsNullOrWhiteSpace(Network))
            parts.Add(Network);
        if (!string.IsNullOrWhiteSpace(Country))
            parts.Add(Country);
        if (!string.IsNullOrWhiteSpace(Status))
            parts.Add(Status);
        if (EpisodeCount is > 0)
            parts.Add(UiText.Format("PanelEpisodeCount", EpisodeCount));
        return string.Join(" | ", parts);
    }

    public string AutomationId
    {
        get
        {
            var identity = string.IsNullOrWhiteSpace(Result.StableId)
                ? Result.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : Result.StableId;
            var sanitizedIdentity = new string(identity
                .Select(character =>
                    char.IsLetterOrDigit(character) ? character : '_')
                .ToArray());
            return $"SeriesCandidate{sanitizedIdentity}";
        }
    }
}

/// <summary>A season heading and its ordered episodes.</summary>
public sealed record EpisodeSeasonGroup(
    string Title,
    IReadOnlyList<EpisodeListItem> Episodes)
{
    internal string ExportTitle { get; init; } = Title;
}

/// <summary>An episode formatted for the grouped list.</summary>
public sealed partial class EpisodeListItem : ObservableObject
{
    private readonly Action? _selectionChanged;

    public EpisodeListItem(
        Episode episode,
        Action? selectionChanged = null)
    {
        _selectionChanged = selectionChanged;
        Episode = episode;
        Code = $"S{episode.Season:D2}E{episode.EpisodeNumber:D2}";
        if (episode.EndEpisode is int endEpisode &&
            endEpisode != episode.EpisodeNumber)
        {
            Code += $"-E{endEpisode:D2}";
        }

        AirDateText = episode.AirDate?.ToString() ?? string.Empty;
    }

    public Episode Episode { get; }
    public string Code { get; }
    public string AirDateText { get; }
    public IReadOnlyList<EpisodeCell> Cells { get; internal set; } = [];

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string SelectionAutomationName =>
        UiText.Format("PanelEpisodeSelectName", Code, Episode.Title);

    partial void OnIsSelectedChanged(bool value) =>
        _selectionChanged?.Invoke();
}

/// <summary>Details for an explicit handoff to the Rename mode.</summary>
public sealed class EpisodesRenameHandoffEventArgs : EventArgs
{
    public EpisodesRenameHandoffEventArgs(
        IReadOnlyList<string> loadedFiles,
        string providerName,
        SearchResult series,
        SeriesInfo seriesInfo,
        IReadOnlyList<Episode> episodes)
    {
        LoadedFiles = loadedFiles;
        ProviderName = providerName;
        Series = series;
        SeriesInfo = seriesInfo;
        Episodes = episodes;
    }

    public IReadOnlyList<string> LoadedFiles { get; }
    public string ProviderName { get; }
    public SearchResult Series { get; }
    public SeriesInfo SeriesInfo { get; }
    public IReadOnlyList<Episode> Episodes { get; }
}
