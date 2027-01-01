using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Episode/series provider backed by The Movie Database (TMDb) API v3.
/// </summary>
public sealed partial class TmdbEpisodeProvider :
    IEpisodeProvider,
    IProviderIdentity,
    IConfiguredMetadataProvider,
    IExactIdMetadataProvider
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<TmdbEpisodeProvider> _logger;
    private readonly IMetadataRequestContext? _requestContext;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;

    /// <inheritdoc />
    public string Name => "TMDB";

    /// <inheritdoc />
    public string ProviderId => "tmdb";

    /// <summary>Initializes a new instance of the <see cref="TmdbEpisodeProvider"/> class.</summary>
    /// <param name="http">The HTTP client used for TMDb API requests.</param>
    /// <param name="cache">The metadata cache for storing API responses.</param>
    /// <param name="config">The API configuration containing the TMDb API key.</param>
    /// <param name="logger">The logger instance.</param>
    public TmdbEpisodeProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        ILogger<TmdbEpisodeProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null,
        IMetadataRequestContext? requestContext = null,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _liveConfiguration = liveConfiguration;
        _logger = logger;
        _requestContext = requestContext;
        _failureDiagnostics = failureDiagnostics;
    }

    /// <summary>Gets a value indicating whether a TMDb API key has been configured.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(GetConfiguration().TmdbApiKey);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        var language = GetLanguage(config);
        if (string.IsNullOrWhiteSpace(config.TmdbApiKey))
        {
            _logger.LogDebug("TMDb API key not configured, skipping series search");
            return Array.Empty<SearchResult>();
        }

        var cacheKey = new MetadataCacheKey(
            "tmdb",
            "tv-search",
            query,
            language,
            "2");
        try
        {
            return await _cache.GetOrCreateAsync<IReadOnlyList<SearchResult>>(cacheKey, async token =>
            {
                var url = $"{config.TmdbBaseUrl}/search/tv?api_key={config.TmdbApiKey}&query={Uri.EscapeDataString(query)}&language={language}";

                _logger.LogDebug("TMDb series search: {Query}", query);

                var response = await _http.GetAsync(
                    url,
                    TmdbEpisodeJsonContext.Default.TmdbTvSearchResponse,
                    token).ConfigureAwait(false);
                if (response?.Results is null)
                    return Array.Empty<SearchResult>();

                return response.Results
                    .Where(r => r is not null)
                    .Select(r => new SearchResult(
                        Name: r.Name ?? r.OriginalName ?? string.Empty,
                        Id: r.Id,
                        YearRange: SimpleDate.TryParse(r.FirstAirDate)?.Year.ToString(CultureInfo.InvariantCulture),
                        PosterUrl: r.PosterPath is not null ? $"{config.TmdbImageBaseUrl}{r.PosterPath}" : null))
                    .ToList()
                    .AsReadOnly();
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<SearchResult>>(),
            ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
            ct: ct,
            isCacheable: static results => results.Count > 0).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (IsAuthenticationFailure(ex.StatusCode))
        {
            RecordAuthenticationFailure(ex.StatusCode!.Value);
            return [];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            _logger.LogWarning("TMDb series search failed: {Failure}", ex.GetType().Name);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(SearchResult series, SortOrder sortOrder = SortOrder.Airdate, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        var language = GetLanguage(config);
        if (string.IsNullOrWhiteSpace(config.TmdbApiKey))
        {
            _logger.LogDebug("TMDb API key not configured, skipping episodes lookup");
            return Array.Empty<Episode>();
        }

        var cacheKey = new MetadataCacheKey(
            "tmdb",
            "tv-episodes",
            MetadataCacheKey.SerializeEpisodeIdentity(series.Id, sortOrder),
            language,
            "2");
        var effectiveTtl = MetadataCachePolicy.GetSeriesTtl(
            series.Status,
            TimeSpan.FromMinutes(config.CacheTtlMinutes));
        var isPartial = false;
        try
        {
            var cachedEpisodes = await _cache.GetOrCreateAsync<IReadOnlyList<Episode>>(cacheKey, async token =>
            {
            // First get series details to know how many seasons
            var detailUrl = $"{config.TmdbBaseUrl}/tv/{series.Id}?api_key={config.TmdbApiKey}&language={language}";
            var detail = await _http.GetAsync(
                detailUrl,
                TmdbEpisodeJsonContext.Default.TmdbTvDetail,
                token).ConfigureAwait(false);

            if (detail?.Seasons is null)
                return Array.Empty<Episode>();

            effectiveTtl = MetadataCachePolicy.GetSeriesTtl(
                detail.Status,
                TimeSpan.FromMinutes(config.CacheTtlMinutes));

            _logger.LogDebug("TMDb fetching {SeasonCount} seasons for {Series}", detail.Seasons.Count, series.Name);

            var episodes = new List<Episode>();
            int absoluteNumber = 1;

            foreach (var season in detail.Seasons.OrderBy(s => s.SeasonNumber))
            {
                var seasonUrl = $"{config.TmdbBaseUrl}/tv/{series.Id}/season/{season.SeasonNumber}?api_key={config.TmdbApiKey}&language={language}";
                var seasonDetail = await _http.GetAsync(
                    seasonUrl,
                    TmdbEpisodeJsonContext.Default.TmdbSeasonDetail,
                    token).ConfigureAwait(false);

                if (seasonDetail?.Episodes is null)
                {
                    // A rate-limited season has no answer. Don't keep a list with a hole in it.
                    isPartial = true;
                    continue;
                }

                foreach (var ep in seasonDetail.Episodes.OrderBy(e => e.EpisodeNumber))
                {
                    var isSpecial = season.SeasonNumber == 0;
                    episodes.Add(new Episode(
                        SeriesName: series.Name,
                        Season: season.SeasonNumber,
                        EpisodeNumber: ep.EpisodeNumber,
                        Title: ep.Name ?? string.Empty,
                        AbsoluteNumber: isSpecial ? null : absoluteNumber,
                        Special: isSpecial ? ep.EpisodeNumber : null,
                        AirDate: SimpleDate.TryParse(ep.AirDate),
                        SeriesId: series.Id.ToString(CultureInfo.InvariantCulture),
                        SortOrder: sortOrder,
                        Runtime: ep.Runtime,
                        Rating: ep.VoteAverage,
                        Overview: ep.Overview,
                        ProviderId: ep.Id?.ToString(CultureInfo.InvariantCulture)));

                    if (!isSpecial) absoluteNumber++;
                }
            }

                    return sortOrder switch
                    {
                        SortOrder.AbsoluteNumber => episodes.OrderBy(e => e.AbsoluteNumber ?? int.MaxValue).ToList().AsReadOnly(),
                        SortOrder.DvdOrder => episodes.OrderBy(e => e.Season).ThenBy(e => e.EpisodeNumber).ToList().AsReadOnly(),
                        _ => episodes.OrderBy(e => e.AirDate).ToList().AsReadOnly()
                    };
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Episode>>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: results => results.Count > 0 && !isPartial,
                ttlSelector: _ => effectiveTtl).ConfigureAwait(false);
            return cachedEpisodes
                .Select(episode => episode with { SeriesName = series.Name })
                .ToList()
                .AsReadOnly();
            }
            catch (HttpRequestException ex) when (IsAuthenticationFailure(ex.StatusCode))
            {
                RecordAuthenticationFailure(ex.StatusCode!.Value);
                return [];
            }
    }

    /// <inheritdoc />
    public async Task<SeriesInfo> GetSeriesInfoAsync(SearchResult series, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        var language = GetLanguage(config);
        if (string.IsNullOrWhiteSpace(config.TmdbApiKey))
        {
            _logger.LogDebug("TMDb API key not configured, skipping series info lookup");
            return new SeriesInfo(
                Name: series.Name, Id: series.Id.ToString(CultureInfo.InvariantCulture),
                Overview: null, Network: null, Status: null, Rating: null,
                Runtime: null, Genres: []);
        }

        var cacheKey = new MetadataCacheKey(
            "tmdb",
            "tv-info",
            MetadataCacheKey.SerializeIdentity(series.Id, series.Name),
            language,
            "2");
        try
        {
            return await _cache.GetOrCreateAsync<SeriesInfo>(cacheKey, async token =>
            {
                var url = $"{config.TmdbBaseUrl}/tv/{series.Id}?api_key={config.TmdbApiKey}&language={language}&append_to_response=external_ids";

            _logger.LogDebug("TMDb series info: {SeriesId}", series.Id);

            var detail = await _http.GetAsync(
                url,
                TmdbEpisodeJsonContext.Default.TmdbTvDetail,
                token).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"TMDb returned no data for series {series.Id}");

            var posterUrl = detail.PosterPath is not null
                ? $"{config.TmdbImageBaseUrl}{detail.PosterPath}"
                : null;
            var start = SimpleDate.TryParse(detail.FirstAirDate);
            var end = detail.Status is "Ended" or "Canceled" ? SimpleDate.TryParse(detail.LastAirDate) : null;

                return new SeriesInfo(
                    Name: detail.Name ?? series.Name,
                    Id: series.Id.ToString(CultureInfo.InvariantCulture),
                    Overview: detail.Overview,
                    Network: detail.Networks?.FirstOrDefault()?.Name,
                    Status: detail.Status,
                    Rating: detail.VoteAverage,
                    Runtime: detail.EpisodeRunTime?.FirstOrDefault(),
                    Genres: detail.Genres?.Select(g => g.Name ?? string.Empty).ToList() ?? [],
                    PosterUrl: posterUrl,
                    StartDate: start,
                    ImdbId: detail.ExternalIds?.ImdbId,
                    TmdbId: detail.Id,
                    Language: detail.OriginalLanguage,
                    AliasNames: null,
                    Country: detail.OriginCountry?.FirstOrDefault(),
                    EpisodeCount: detail.NumberOfEpisodes,
                    SeasonCount: detail.NumberOfSeasons,
                    YearRange: SeriesInfo.FormatYearRange(start, end),
                    MediaType: detail.Type,
                    Votes: detail.VoteCount,
                    ExternalIds: new ExternalIds(
                        ImdbId: detail.ExternalIds?.ImdbId,
                        TmdbId: detail.Id.ToString(CultureInfo.InvariantCulture),
                        TvdbId: detail.ExternalIds?.TvdbId?.ToString(
                            CultureInfo.InvariantCulture)));
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<SeriesInfo>(),
            ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
            ct: ct,
            isCacheable: static info =>
                info.TmdbId.HasValue &&
                !string.IsNullOrWhiteSpace(info.Name)).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (IsAuthenticationFailure(ex.StatusCode))
        {
            RecordAuthenticationFailure(ex.StatusCode!.Value);
            return new SeriesInfo(
                series.Name,
                series.Id.ToString(CultureInfo.InvariantCulture),
                null,
                null,
                null,
                null,
                null,
                []);
        }
    }

    /// <summary>Gets the plot, air date and rating of one episode.</summary>
    /// <param name="seriesId">The TMDb identifier of the series.</param>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The details, or <c>null</c> without an API key or when TMDb returns nothing.</returns>
    internal async Task<TmdbEpisodeDetail?> GetEpisodeDetailAsync(
        int seriesId,
        int season,
        int episode,
        CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.TmdbApiKey))
            return null;

        var url = $"{config.TmdbBaseUrl}/tv/{seriesId}/season/{season}/episode/{episode}" +
            $"?api_key={config.TmdbApiKey}&language={GetLanguage(config)}";
        return await _http
            .GetAsync(url, TmdbEpisodeJsonContext.Default.TmdbEpisodeDetail, ct)
            .ConfigureAwait(false);
    }

    private ApiConfiguration GetConfiguration() => _liveConfiguration?.Current.Api ?? _config;

    private string GetLanguage(ApiConfiguration config) =>
        _requestContext?.Language ?? config.Language;

    private static bool IsAuthenticationFailure(HttpStatusCode? statusCode) =>
        statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    private void RecordAuthenticationFailure(HttpStatusCode statusCode)
    {
        _failureDiagnostics?.RecordAuthenticationFailure(
            Name,
            statusCode,
            "tmdb_api_key");
        _logger.LogWarning(
            "TMDb authentication failed with HTTP {StatusCode}",
            (int)statusCode);
    }

    #region TMDb JSON DTOs

    private sealed class TmdbTvSearchResponse
    {
        public List<TmdbTvSearchResult>? Results { get; set; }
    }

    private sealed class TmdbTvSearchResult
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        [JsonPropertyName("original_name")]
        public string? OriginalName { get; set; }
        [JsonPropertyName("first_air_date")]
        public string? FirstAirDate { get; set; }
        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }
    }

    private sealed class TmdbTvDetail
    {
        public int Id { get; set; }
        public string? Type { get; set; }
        [JsonPropertyName("number_of_seasons")]
        public int? NumberOfSeasons { get; set; }
        [JsonPropertyName("vote_count")]
        public int? VoteCount { get; set; }
        [JsonPropertyName("last_air_date")]
        public string? LastAirDate { get; set; }
        public string? Name { get; set; }
        public string? Overview { get; set; }
        public string? Status { get; set; }
        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }
        [JsonPropertyName("vote_average")]
        public double? VoteAverage { get; set; }
        [JsonPropertyName("first_air_date")]
        public string? FirstAirDate { get; set; }
        [JsonPropertyName("original_language")]
        public string? OriginalLanguage { get; set; }
        [JsonPropertyName("episode_run_time")]
        public List<int>? EpisodeRunTime { get; set; }
        [JsonPropertyName("origin_country")]
        public List<string>? OriginCountry { get; set; }
        [JsonPropertyName("number_of_episodes")]
        public int? NumberOfEpisodes { get; set; }
        public List<TmdbGenre>? Genres { get; set; }
        public List<TmdbNetwork>? Networks { get; set; }
        public List<TmdbSeason>? Seasons { get; set; }
        [JsonPropertyName("external_ids")]
        public TmdbExternalIds? ExternalIds { get; set; }
    }

    private sealed class TmdbGenre { public string? Name { get; set; } }
    private sealed class TmdbNetwork { public string? Name { get; set; } }

    private sealed class TmdbSeason
    {
        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; set; }
    }

    private sealed class TmdbSeasonDetail
    {
        public List<TmdbEpisodeDetail>? Episodes { get; set; }
    }

    internal sealed class TmdbEpisodeDetail
    {
        public int? Id { get; set; }
        [JsonPropertyName("episode_number")]
        public int EpisodeNumber { get; set; }
        public string? Name { get; set; }
        public string? Overview { get; set; }
        [JsonPropertyName("air_date")]
        public string? AirDate { get; set; }
        [JsonPropertyName("vote_average")]
        public double? VoteAverage { get; set; }
        public int? Runtime { get; set; }
    }

    private sealed class TmdbExternalIds
    {
        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }
        [JsonPropertyName("tvdb_id")]
        public int? TvdbId { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(TmdbTvSearchResponse))]
    [JsonSerializable(typeof(TmdbTvDetail))]
    [JsonSerializable(typeof(TmdbSeasonDetail))]
    [JsonSerializable(typeof(TmdbEpisodeDetail))]
    private partial class TmdbEpisodeJsonContext : JsonSerializerContext;

    #endregion
}
