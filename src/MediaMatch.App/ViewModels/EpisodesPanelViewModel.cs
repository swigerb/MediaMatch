using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
public partial class EpisodesPanelViewModel : ViewModelBase
{
    private readonly IReadOnlyList<EpisodeDatasource> _datasources;
    private readonly ILiveProviderConfiguration? _providerConfiguration;
    private readonly AniDbConfiguration? _aniDbConfiguration;
    private readonly ILogger<EpisodesPanelViewModel> _logger;

    /// <summary>Gets the collection of episodes returned by search.</summary>
    public ObservableCollection<Episode> Episodes { get; } = [];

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
    public string[] DatasourceOptions { get; }

    /// <summary>Gets the available season filter labels.</summary>
    public string[] SeasonOptions { get; } = ["All Seasons", "Season 1", "Season 2", "Season 3", "Specials"];

    /// <summary>Gets the available episode ordering labels.</summary>
    public string[] OrderOptions { get; } = ["Airdate", "DVD", "Absolute"];

    /// <summary>Gets the available language labels.</summary>
    public string[] LanguageOptions { get; } = ["English", "Japanese", "German", "French", "Spanish"];

    /// <summary>Gets a value indicating whether any episodes have been loaded.</summary>
    public bool HasEpisodes => Episodes.Count > 0;

    /// <summary>Gets a value indicating whether no episodes are loaded and no search is running.</summary>
    public bool HasNoEpisodes => Episodes.Count == 0 && !IsSearching;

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
        ILogger<EpisodesPanelViewModel>? logger)
    {
        ArgumentNullException.ThrowIfNull(episodeProviders);
        _providerConfiguration = providerConfiguration;
        _aniDbConfiguration = aniDbConfiguration;
        _datasources = BuildDatasources(episodeProviders, providerConfiguration, aniDbConfiguration);
        DatasourceOptions = _datasources.Select(datasource => datasource.Label).ToArray();
        _logger = logger ?? NullLogger<EpisodesPanelViewModel>.Instance;

        Episodes.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasEpisodes));
            OnPropertyChanged(nameof(HasNoEpisodes));
        };
    }

    /// <summary>Creates the view model from the production host service provider.</summary>
    public static EpisodesPanelViewModel Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new EpisodesPanelViewModel(
            services.GetServices<IEpisodeProvider>(),
            services.GetRequiredService<ILiveProviderConfiguration>(),
            services.GetRequiredService<AniDbConfiguration>(),
            services.GetRequiredService<ILogger<EpisodesPanelViewModel>>());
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

    [RelayCommand]
    private async Task FindAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;

        if (SelectedDatasourceIndex < 0 ||
            SelectedDatasourceIndex >= _datasources.Count)
        {
            StatusMessage = "Select a supported, configured datasource.";
            return;
        }

        if (SelectedOrderIndex < (int)SortOrder.Airdate ||
            SelectedOrderIndex > (int)SortOrder.AbsoluteNumber)
        {
            StatusMessage = "Select a supported episode order.";
            return;
        }

        IsSearching = true;
        Episodes.Clear();
        StatusMessage = $"Searching for \"{SearchQuery}\"...";

        try
        {
            var datasource = _datasources[SelectedDatasourceIndex];
            if (!IsProviderConfigured(
                    datasource.Provider,
                    _providerConfiguration,
                    _aniDbConfiguration))
            {
                StatusMessage =
                    $"The selected datasource ({datasource.Label}) is no longer configured.";
                return;
            }

            if (datasource.Provider is IAniDbProvider aniDbProvider)
            {
                await FindAniDbAsync(aniDbProvider);
                return;
            }

            var results = await datasource.Provider.SearchAsync(SearchQuery);
            if (results.Count == 0)
            {
                StatusMessage = "No results found.";
                return;
            }

            if (results.Count > 1)
            {
                StatusMessage =
                    $"{results.Count} matching series found. Refine the query; no ambiguous result was selected.";
                return;
            }

            var selected = results[0];
            BreadcrumbText = $"Search Results > {selected.Name}";
            var episodes = await datasource.Provider.GetEpisodesAsync(
                selected,
                (SortOrder)SelectedOrderIndex);
            foreach (var ep in episodes)
            {
                Episodes.Add(ep);
            }

            StatusMessage = $"{Episodes.Count} episode(s) found.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Episode search failed for {Query}", SearchQuery);
            StatusMessage = $"Search error: {ex.Message}";
        }
        finally
        {
            IsSearching = false;
        }
    }

    private async Task FindAniDbAsync(IAniDbProvider provider)
    {
        if (!int.TryParse(SearchQuery.Trim(), out var animeId) || animeId <= 0)
        {
            StatusMessage =
                "AniDB title search is unavailable. Enter the configured AniDB anime ID.";
            return;
        }

        var episodes = await provider.GetAnimeEpisodesAsync(animeId);
        foreach (var episode in episodes)
            Episodes.Add(episode);

        BreadcrumbText = $"AniDB > {animeId}";
        StatusMessage = $"{Episodes.Count} episode(s) found.";
    }

    private static IReadOnlyList<EpisodeDatasource> BuildDatasources(
        IEnumerable<IEpisodeProvider> providers,
        ILiveProviderConfiguration? providerConfiguration,
        AniDbConfiguration? aniDbConfiguration)
    {
        var datasources = new List<EpisodeDatasource>();
        foreach (var provider in providers)
        {
            if (!IsProviderConfigured(
                    provider,
                    providerConfiguration,
                    aniDbConfiguration) ||
                datasources.Any(item =>
                    string.Equals(
                        item.Provider.Name,
                        provider.Name,
                        StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            datasources.Add(new EpisodeDatasource(provider, provider.Name switch
            {
                "TMDb" => "TheMovieDB",
                "TVDb" => "TheTVDB",
                "TVMaze" => "TVmaze",
                "AniDB" => "AniDB",
                _ => provider.Name
            }));
        }

        return datasources;
    }

    private static bool IsProviderConfigured(
        IEpisodeProvider provider,
        ILiveProviderConfiguration? providerConfiguration,
        AniDbConfiguration? aniDbConfiguration) =>
        provider.Name switch
        {
            "TMDb" => !string.IsNullOrWhiteSpace(
                providerConfiguration?.Current.ApiKeys.TmdbApiKey),
            "TVDb" => !string.IsNullOrWhiteSpace(
                providerConfiguration?.Current.ApiKeys.TvdbApiKey),
            "TVMaze" => provider is IConfiguredMetadataProvider
            {
                IsConfigured: true
            },
            "AniDB" => provider is IAniDbProvider &&
                !string.IsNullOrWhiteSpace(aniDbConfiguration?.ClientName),
            _ => false
        };

    private sealed record EpisodeDatasource(
        IEpisodeProvider Provider,
        string Label);
}

internal readonly record struct EpisodesPanelSelections(
    int Datasource,
    int Season,
    int Order,
    int Language);
