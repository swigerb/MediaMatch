using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Observability;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Episode and series provider backed by the unauthenticated TVmaze public API.</summary>
public sealed partial class TvMazeEpisodeProvider :
    IEpisodeProvider,
    IProviderIdentity,
    IConfiguredMetadataProvider,
    IExactIdMetadataProvider,
    IEpisodeProviderCapabilities
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<TvMazeEpisodeProvider> _logger;

    /// <inheritdoc />
    public string Name => "TVmaze";

    /// <inheritdoc />
    public string ProviderId => "tvmaze";

    /// <summary>TVmaze public API requests do not require credentials.</summary>
    public bool IsConfigured => true;

    /// <inheritdoc />
    public bool SupportsLocalizedEpisodeTitles => false;

    /// <summary>Initializes a new TVmaze provider.</summary>
    public TvMazeEpisodeProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        ILogger<TvMazeEpisodeProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _logger = logger;
        _liveConfiguration = liveConfiguration;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(
        string query,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var config = GetConfiguration();
        var cacheKey = new MetadataCacheKey(
            "tvmaze",
            "series-search",
            query.Trim(),
            "none",
            "2");

        try
        {
            return await _cache.GetOrCreateAsync<IReadOnlyList<SearchResult>>(
                cacheKey,
                async token =>
                {
                    var url =
                        $"{config.TvMazeBaseUrl.TrimEnd('/')}/search/shows?q={Uri.EscapeDataString(query.Trim())}";
                    _logger.LogDebug("TVmaze series search: {Query}", query);
                    var response = await _http
                        .GetAsync(url, TvMazeJsonContext.Default.ListTvMazeSearchResult, token)
                        .ConfigureAwait(false);
                    return (response ?? [])
                        .Select(result => result?.Show)
                        .OfType<TvMazeShow>()
                        .Where(show => show.Id > 0 && !string.IsNullOrWhiteSpace(show.Name))
                        .Select(show => new SearchResult(
                            show.Name!,
                            show.Id,
                            Status: show.Status,
                            Details: show.HasDetails ? MapShow(show) : null))
                        .ToList()
                        .AsReadOnly();
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<SearchResult>>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static results => results.Count > 0).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            _logger.LogWarning(ex, "TVmaze series search failed");
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        SearchResult series,
        SortOrder sortOrder = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        ValidateSeriesId(series.Id);
        if (sortOrder != SortOrder.Airdate)
        {
            _logger.LogWarning(
                "TVmaze does not support {SortOrder} episode ordering; only airdate ordering is available",
                sortOrder);
            return Array.Empty<Episode>();
        }

        var config = GetConfiguration();
        var cacheKey = new MetadataCacheKey(
            "tvmaze",
            "episodes",
            MetadataCacheKey.SerializeEpisodeIdentity(series.Id),
            "none",
            "2");

        var cachedEpisodes = await _cache.GetOrCreateAsync<IReadOnlyList<Episode>>(
            cacheKey,
            async token =>
            {
                var url =
                    $"{config.TvMazeBaseUrl.TrimEnd('/')}/shows/{series.Id}/episodes?specials=1";
                _logger.LogDebug(
                    "TVmaze fetching episodes for {SeriesId}",
                    series.Id);
                var response = await _http
                    .GetAsync(url, TvMazeJsonContext.Default.ListTvMazeEpisode, token)
                    .ConfigureAwait(false);
                if (response is null)
                    return Array.Empty<Episode>();

                var validRows = response
                    .Where(episode =>
                        episode is not null &&
                        !string.IsNullOrWhiteSpace(episode.Name) &&
                        episode.Season.HasValue &&
                        episode.Season.Value >= 0 &&
                        (episode.Number is > 0 || episode.Number is null))
                    .OrderBy(episode => episode.Airdate ?? "9999-12-31")
                    .ThenBy(episode => episode.Id ?? 0)
                    .ToList();
                var nextSpecial = validRows
                    .Where(episode =>
                        episode.Season == 0 &&
                        episode.Number is > 0)
                    .Select(episode => episode.Number!.Value)
                    .DefaultIfEmpty()
                    .Max() + 1;
                return validRows
                    .Select(episode =>
                    {
                        var isSpecial =
                            episode.Season == 0 ||
                            episode.Number is null;
                        var episodeNumber = isSpecial
                            ? episode.Number ?? nextSpecial++
                            : episode.Number.GetValueOrDefault();
                        return new Episode(
                            SeriesName: series.Name,
                            Season: isSpecial ? 0 : episode.Season.GetValueOrDefault(),
                            EpisodeNumber: episodeNumber,
                            Title: episode.Name!,
                            AbsoluteNumber: null,
                            Special: isSpecial ? episodeNumber : null,
                            AirDate: SimpleDate.TryParse(episode.Airdate),
                            SeriesId: series.Id.ToString(CultureInfo.InvariantCulture),
                            SortOrder: SortOrder.Airdate,
                            Runtime: episode.Runtime,
                            Rating: episode.Rating?.Average,
                            Overview: AnimeMetadataSupport.PlainText(episode.Summary),
                            ProviderId: episode.Id?.ToString(CultureInfo.InvariantCulture));
                    })
                    .OrderBy(episode => episode.AirDate ?? new SimpleDate(9999, 12, 31))
                    .ThenBy(episode => episode.Season)
                    .ThenBy(episode => episode.EpisodeNumber)
                    .ToList()
                    .AsReadOnly();
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Episode>>(),
            ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
            ct: ct,
            isCacheable: static episodes => episodes.Count > 0,
            ttlSelector: _ => MetadataCachePolicy.GetSeriesTtl(
                series.Status,
                TimeSpan.FromMinutes(config.CacheTtlMinutes))).ConfigureAwait(false);
        return cachedEpisodes
            .Select(episode => episode with { SeriesName = series.Name })
            .ToList()
            .AsReadOnly();
    }

    /// <inheritdoc />
    public async Task<SeriesInfo> GetSeriesInfoAsync(
        SearchResult series,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        ValidateSeriesId(series.Id);
        ct.ThrowIfCancellationRequested();
        if (series.Details is { } details && details.Id == series.Id.ToString(CultureInfo.InvariantCulture))
            return details;

        var config = GetConfiguration();
        var cacheKey = new MetadataCacheKey(
            "tvmaze",
            "series-info",
            MetadataCacheKey.SerializeIdentity(series.Id, series.Name),
            "none",
            "3");

        return await _cache.GetOrCreateAsync<SeriesInfo>(
            cacheKey,
            async token =>
            {
                var url =
                    $"{config.TvMazeBaseUrl.TrimEnd('/')}/shows/{series.Id}";
                var response = await _http
                    .GetAsync(url, TvMazeJsonContext.Default.TvMazeShow, token)
                    .ConfigureAwait(false)
                    ?? throw new InvalidOperationException(
                        $"TVmaze returned no data for series {series.Id}");
                if (response.Id != series.Id)
                {
                    throw new InvalidOperationException(
                        $"TVmaze returned series {response.Id} for requested series {series.Id}");
                }

                if (string.IsNullOrWhiteSpace(response.Name))
                {
                    throw new InvalidOperationException(
                        $"TVmaze returned an empty name for series {series.Id}");
                }

                return MapShow(response) with { AliasNames = series.AliasNames };
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<SeriesInfo>(),
            ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
            ct: ct,
            isCacheable: static info =>
                !string.IsNullOrWhiteSpace(info.Id) &&
                !string.IsNullOrWhiteSpace(info.Name)).ConfigureAwait(false);
    }

    private static SeriesInfo MapShow(TvMazeShow show)
    {
        var id = show.Id.ToString(CultureInfo.InvariantCulture);
        var start = SimpleDate.TryParse(show.Premiered);
        var end = SimpleDate.TryParse(show.Ended);
        return new SeriesInfo(
            Name: show.Name!,
            Id: id,
            Overview: AnimeMetadataSupport.PlainText(show.Summary),
            Network: show.Network?.Name ?? show.WebChannel?.Name,
            Status: show.Status,
            Rating: show.Rating?.Average,
            Runtime: show.AverageRuntime ?? show.Runtime,
            Genres: show.Genres?.Where(genre => !string.IsNullOrWhiteSpace(genre)).ToList() ?? [],
            PosterUrl: show.Image?.Original ?? show.Image?.Medium,
            StartDate: start,
            ImdbId: show.Externals?.Imdb,
            Language: show.Language,
            Country: show.Network?.Country?.Code ?? show.WebChannel?.Country?.Code,
            ExternalIds: new ExternalIds(
                ImdbId: show.Externals?.Imdb,
                TvdbId: show.Externals?.TheTvdb?.ToString(CultureInfo.InvariantCulture),
                TvMazeId: id),
            YearRange: SeriesInfo.FormatYearRange(start, end),
            MediaType: show.Type);
    }

    private ApiConfiguration GetConfiguration() =>
        _liveConfiguration?.Current.Api ?? _config;

    private static void ValidateSeriesId(int id) =>
        ArgumentOutOfRangeException.ThrowIfLessThan(id, 1);

    private sealed class TvMazeSearchResult
    {
        public TvMazeShow? Show { get; set; }
    }

    private sealed class TvMazeShow
    {
        // A bare ID and title are enough to select a show, but not to replace
        // the series detail lookup used by matching and Rename.
        public bool HasDetails => Language is not null || Status is not null || Runtime is not null ||
            AverageRuntime is not null || Premiered is not null || Ended is not null || Type is not null ||
            Summary is not null || Genres is not null || Rating is not null || Network is not null ||
            WebChannel is not null || Image is not null || Externals is not null;

        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Language { get; set; }
        public string? Status { get; set; }
        public int? Runtime { get; set; }
        public int? AverageRuntime { get; set; }
        public string? Premiered { get; set; }
        public string? Ended { get; set; }
        public string? Type { get; set; }
        public string? Summary { get; set; }
        public List<string>? Genres { get; set; }
        public TvMazeRating? Rating { get; set; }
        public TvMazeNetwork? Network { get; set; }
        public TvMazeNetwork? WebChannel { get; set; }
        public TvMazeImage? Image { get; set; }
        public TvMazeExternalIds? Externals { get; set; }
    }

    private sealed class TvMazeEpisode
    {
        public int? Id { get; set; }
        public int? Season { get; set; }
        public int? Number { get; set; }
        public string? Name { get; set; }
        public string? Airdate { get; set; }
        public int? Runtime { get; set; }
        public TvMazeRating? Rating { get; set; }
        public string? Summary { get; set; }
    }

    private sealed class TvMazeRating
    {
        public double? Average { get; set; }
    }

    private sealed class TvMazeNetwork
    {
        public string? Name { get; set; }
        public TvMazeCountry? Country { get; set; }
    }

    private sealed class TvMazeCountry
    {
        public string? Code { get; set; }
    }

    private sealed class TvMazeImage
    {
        public string? Medium { get; set; }
        public string? Original { get; set; }
    }

    private sealed class TvMazeExternalIds
    {
        public string? Imdb { get; set; }
        public int? TheTvdb { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(List<TvMazeSearchResult>))]
    [JsonSerializable(typeof(List<TvMazeEpisode>))]
    [JsonSerializable(typeof(TvMazeShow))]
    private partial class TvMazeJsonContext : JsonSerializerContext;
}
