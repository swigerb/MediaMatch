using System.Globalization;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Keyless anime metadata backed by Jikan's public MyAnimeList mirror.</summary>
public sealed partial class JikanMetadataProvider :
    IMediaMetadataProvider,
    IEpisodeProvider,
    IExactIdMetadataProvider
{
    // Jikan returns at most 100 episode rows per page. This cap bounds malformed
    // responses even when a series episode count is unavailable.
    private const int EpisodePageSize = 100;
    private const int MaximumEpisodePages = 100;
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly AppSettings _settings;
    private readonly ILogger<JikanMetadataProvider> _logger;

    public JikanMetadataProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        AppSettings settings,
        ILogger<JikanMetadataProvider> logger)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _settings = settings;
        _logger = logger;
    }

    public string Id => "jikan";

    public string DisplayName => "Jikan";

    public string Name => DisplayName;

    public MediaKinds SupportedKinds => MediaKinds.Anime;

    public ProviderAuthMode AuthMode => ProviderAuthMode.Keyless;

    public bool IsConfigured => true;

    public string AttributionText =>
        "Anime episode data provided by Jikan, an unofficial MyAnimeList API.";

    public string AttributionUrl => "https://jikan.moe/";

    public async Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Title);
        var requestedSeason = query.Season.GetValueOrDefault(1);
        var key = new MetadataCacheKey(
            Id,
            "anime-search",
            MetadataCacheKey.SerializeIdentity(
                query.Title,
                _settings.AnimeTitleLanguage),
            requestedSeason.ToString(CultureInfo.InvariantCulture),
            "2");

        try
        {
            return await _cache.GetOrCreateAsync(
                key,
                async token =>
                {
                    var url = $"{BaseUrl}/anime?q={Uri.EscapeDataString(query.Title.Trim())}&sfw=true";
                    _logger.LogDebug("Jikan anime search: {Query}", query.Title);
                    var response = await _http
                        .GetAsync(url, JikanJsonContext.Default.JikanSearchResponse, token)
                        .ConfigureAwait(false);
                    return (IReadOnlyList<MediaCandidate>)(response?.Data ?? [])
                        .Where(anime => anime.MalId > 0)
                        .Where(anime =>
                            AnimeMetadataSupport.GetSeason(
                                FirstTitle(anime)) == requestedSeason)
                        .Select(anime => CreateCandidate(anime, requestedSeason))
                        .Where(candidate => !string.IsNullOrWhiteSpace(candidate.Title))
                        .ToList()
                        .AsReadOnly();
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<MediaCandidate>>(),
                ttl: MetadataCachePolicy.SearchTtl,
                ct: ct,
                isCacheable: static candidates => candidates.Count > 0)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is not OperationCanceledException &&
            ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Jikan search failed for {Query}", query.Title);
            return [];
        }
    }

    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        string providerSeriesId,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        if (!TryParseSeriesId(providerSeriesId, out var malId, out var season))
            return [];

        if (order == SortOrder.DvdOrder)
        {
            _logger.LogWarning(
                "Jikan does not support DVD episode ordering for {MalId}",
                malId);
            return [];
        }

        try
        {
            var details = await GetDetailsAsync(malId, ct).ConfigureAwait(false);
            if (details is null)
                return [];

            var key = new MetadataCacheKey(
                Id,
                "episodes",
                MetadataCacheKey.SerializeIdentity(malId, season),
                _settings.AnimeTitleLanguage.ToString(),
                "2");
            var cached = await _cache.GetOrCreateAsync(
                key,
                async token => await FetchEpisodesAsync(
                        malId,
                        season,
                        details,
                        order,
                        token)
                    .ConfigureAwait(false),
                MetadataCacheJsonSerializerContext.GetTypeInfo<JikanEpisodeFetchResult>(),
                ttl: MetadataCachePolicy.GetSeriesTtl(details.Status, MetadataCachePolicy.MaximumTtl),
                ct: ct,
                isCacheable: static result =>
                    result.IsComplete &&
                    result.Episodes.Count > 0)
                .ConfigureAwait(false);
            return cached.Episodes;
        }
        catch (Exception ex) when (
            ex is not OperationCanceledException &&
            ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Jikan episode lookup failed for MAL ID {MalId}", malId);
            return [];
        }
    }

    public async Task<MediaCandidate?> LookupByExternalIdAsync(
        ExternalIdType idType,
        string externalId,
        CancellationToken ct = default)
    {
        if (idType != ExternalIdType.Mal ||
            !ExternalIds.TryNormalize(idType, externalId, out var normalized) ||
            !long.TryParse(
                normalized,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var malId))
        {
            return null;
        }

        var details = await GetDetailsAsync(malId, ct).ConfigureAwait(false);
        return details is null ? null : CreateCandidate(details, 1);
    }

    public async Task<IReadOnlyList<SearchResult>> SearchAsync(
        string query,
        CancellationToken ct = default)
    {
        var candidates = await SearchAsync(
                new MediaSearchQuery(query, MediaKinds.Anime),
                ct)
            .ConfigureAwait(false);
        return candidates
            .Select(candidate => new SearchResult(
                candidate.Title,
                int.Parse(
                    candidate.ProviderId,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture),
                candidate.Aliases,
                candidate.ExternalIds))
            .ToList()
            .AsReadOnly();
    }

    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        SearchResult series,
        SortOrder sortOrder = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        var malId = series.ExternalIds?.MalId ??
            series.Id.ToString(CultureInfo.InvariantCulture);
        return await GetEpisodesAsync(
                $"{malId}@1",
                sortOrder,
                ct)
            .ConfigureAwait(false);
    }

    public async Task<SeriesInfo> GetSeriesInfoAsync(
        SearchResult series,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        var candidate = await LookupByExternalIdAsync(
                ExternalIdType.Mal,
                series.Id.ToString(CultureInfo.InvariantCulture),
                ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Jikan returned no data for MAL ID {series.Id}.");
        return CreateSeriesInfo(candidate);
    }

    public static bool TryParseSeriesId(
        string? value,
        out long malId,
        out int season)
    {
        malId = 0;
        season = 1;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var parts = value.Split('@', 2);
        if (!long.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out malId) ||
            malId <= 0)
        {
            return false;
        }

        return parts.Length < 2 ||
            int.TryParse(
                parts[1],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out season) &&
            season > 0;
    }

    internal static SeriesInfo CreateSeriesInfo(MediaCandidate candidate) =>
        new(
            candidate.Title,
            candidate.ProviderId,
            candidate.ShortOverview,
            candidate.NetworkOrStudio,
            candidate.Status,
            null,
            null,
            [],
            StartDate: candidate.PremiereYear is > 0
                ? new SimpleDate(candidate.PremiereYear.Value, 1, 1)
                : null,
            AliasNames: candidate.Aliases,
            Country: candidate.Country,
            ExternalIds: candidate.ExternalIds);

    private string BaseUrl => _config.JikanBaseUrl.TrimEnd('/');

    private async Task<JikanAnime?> GetDetailsAsync(
        long malId,
        CancellationToken ct)
    {
        var key = new MetadataCacheKey(
            Id,
            "anime-details",
            malId.ToString(CultureInfo.InvariantCulture),
            "none",
            "1");
        try
        {
            return await _cache.GetOrCreateAsync(
                key,
                async token =>
                {
                    var response = await _http
                        .GetAsync(
                            $"{BaseUrl}/anime/{malId}",
                            JikanJsonContext.Default.JikanDetailsResponse,
                            token)
                        .ConfigureAwait(false);
                    return response?.Data;
                },
                JikanJsonContext.Default.JikanAnime,
                ttl: MetadataCachePolicy.SearchTtl,
                ct: ct,
                isCacheable: static anime => anime is not null).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is not OperationCanceledException &&
            ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Jikan details lookup failed for MAL ID {MalId}", malId);
            return null;
        }
    }

    private async Task<JikanEpisodeFetchResult> FetchEpisodesAsync(
        long malId,
        int season,
        JikanAnime details,
        SortOrder order,
        CancellationToken ct)
    {
        var episodes = new List<Episode>();
        var isComplete = false;
        var maximumPages = details.Episodes is > 0
            ? Math.Min(
                MaximumEpisodePages,
                (details.Episodes.Value - 1) / EpisodePageSize + 1)
            : MaximumEpisodePages;

        for (var page = 1; page <= maximumPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            JikanEpisodesResponse? response;
            try
            {
                response = await _http
                    .GetAsync(
                        $"{BaseUrl}/anime/{malId}/episodes?page={page}",
                        JikanJsonContext.Default.JikanEpisodesResponse,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (
                ex is not OperationCanceledException &&
                ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Jikan episode page {Page} failed for MAL ID {MalId}; returning {Count} collected episodes",
                    page,
                    malId,
                    episodes.Count);
                break;
            }

            if (response is null)
            {
                _logger.LogWarning(
                    "Jikan episode page {Page} returned no response for MAL ID {MalId}; returning {Count} collected episodes",
                    page,
                    malId,
                    episodes.Count);
                break;
            }

            var rows = response.Data;
            if (rows is null || rows.Count == 0)
            {
                _logger.LogWarning(
                    "Jikan episode page {Page} was empty for MAL ID {MalId}; returning {Count} collected episodes",
                    page,
                    malId,
                    episodes.Count);
                break;
            }

            foreach (var row in rows)
            {
                var number = row.MalId > 0 ? row.MalId : episodes.Count + 1;
                episodes.Add(new Episode(
                    Title(details),
                    season,
                    number,
                    row.Title ?? row.TitleRomanji ?? $"Episode {number}",
                    AbsoluteNumber: row.MalId > 0 ? row.MalId : number,
                    AirDate: ParseDate(row.Aired),
                    SeriesId: $"{malId}@{season}",
                    SortOrder: SortOrder.Airdate,
                    ExternalIds: new ExternalIds(
                        MalId: malId.ToString(CultureInfo.InvariantCulture))));
            }

            if (details.Episodes is int expectedCount &&
                episodes.Count >= expectedCount)
            {
                isComplete = true;
                break;
            }

            if (response.Pagination?.HasNextPage != true)
            {
                isComplete = true;
                break;
            }

            if (response.Pagination.LastVisiblePage is int lastPage &&
                lastPage <= page)
            {
                _logger.LogWarning(
                    "Jikan episode pagination did not advance beyond page {Page} for MAL ID {MalId}; returning {Count} collected episodes",
                    page,
                    malId,
                    episodes.Count);
                break;
            }

            if (page == maximumPages)
            {
                _logger.LogWarning(
                    "Jikan episode pagination reached the {PageCount}-page limit for MAL ID {MalId}; returning {Count} collected episodes",
                    maximumPages,
                    malId,
                    episodes.Count);
            }
        }

        var ordered = order == SortOrder.AbsoluteNumber
            ? episodes.OrderBy(episode =>
                episode.AbsoluteNumber ?? episode.EpisodeNumber)
            : episodes.OrderBy(episode =>
                episode.AirDate ?? new SimpleDate(9999, 12, 31));
        return new JikanEpisodeFetchResult(
            ordered
                .ThenBy(episode => episode.EpisodeNumber)
                .ToList()
                .AsReadOnly(),
            isComplete);
    }

    private MediaCandidate CreateCandidate(JikanAnime anime, int season)
    {
        var aliases = new List<string?>
        {
            anime.Title,
            anime.TitleEnglish,
            anime.TitleJapanese
        };
        aliases.AddRange(anime.TitleSynonyms ?? []);
        aliases.AddRange((anime.Titles ?? []).Select(title => title.Title));
        var providerAliases = AnimeMetadataSupport.Aliases(aliases.ToArray());
        var seasonlessAliases = providerAliases
            .Where(alias => AnimeMetadataSupport.GetSeason(alias) == season)
            .Select(AnimeMetadataSupport.StripSeason)
            .Where(alias => !string.IsNullOrWhiteSpace(alias));
        var id = anime.MalId.ToString(CultureInfo.InvariantCulture);
        return new MediaCandidate(
            id,
            Title(anime),
            MediaKinds.Anime,
            ProviderSeriesId: $"{id}@{season}",
            PremiereYear: anime.Year ?? ParseYear(anime.Aired?.From),
            Country: anime.Country,
            NetworkOrStudio: anime.Studios?
                .Select(studio => studio.Name)
                .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)),
            Status: anime.Status,
            ShortOverview: AnimeMetadataSupport.PlainText(anime.Synopsis),
            Ids: new ExternalIds(MalId: id),
            Aliases: AnimeMetadataSupport.Aliases(
                providerAliases.Concat(seasonlessAliases).ToArray()),
            ProviderSource: Id);
    }

    private string Title(JikanAnime anime) =>
        AnimeMetadataSupport.ResolveTitle(
            _settings,
            anime.TitleEnglish,
            anime.Title,
            anime.TitleJapanese);

    private static string FirstTitle(JikanAnime anime) =>
        anime.TitleEnglish ?? anime.Title ?? anime.TitleJapanese ?? string.Empty;

    private static int? ParseYear(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var date)
            ? date.Year
            : null;

    private static SimpleDate? ParseDate(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var date)
            ? new SimpleDate(date.Year, date.Month, date.Day)
            : null;

    private sealed class JikanSearchResponse
    {
        public List<JikanAnime>? Data { get; set; }
    }

    private sealed class JikanDetailsResponse
    {
        public JikanAnime? Data { get; set; }
    }

    private sealed class JikanEpisodesResponse
    {
        public List<JikanEpisode>? Data { get; set; }
        public JikanPagination? Pagination { get; set; }
    }

    private sealed class JikanPagination
    {
        [JsonPropertyName("has_next_page")]
        public bool HasNextPage { get; set; }

        [JsonPropertyName("last_visible_page")]
        public int? LastVisiblePage { get; set; }
    }

    internal sealed record JikanEpisodeFetchResult(
        IReadOnlyList<Episode> Episodes,
        bool IsComplete);

    private sealed class JikanAnime
    {
        [JsonPropertyName("mal_id")]
        public long MalId { get; set; }

        public string? Title { get; set; }

        [JsonPropertyName("title_english")]
        public string? TitleEnglish { get; set; }

        [JsonPropertyName("title_japanese")]
        public string? TitleJapanese { get; set; }

        [JsonPropertyName("title_synonyms")]
        public List<string>? TitleSynonyms { get; set; }

        public List<JikanTitle>? Titles { get; set; }
        public int? Year { get; set; }
        public int? Episodes { get; set; }
        public string? Status { get; set; }
        public string? Synopsis { get; set; }
        public string? Country { get; set; }
        public JikanAired? Aired { get; set; }
        public List<JikanStudio>? Studios { get; set; }
    }

    private sealed class JikanTitle
    {
        public string? Title { get; set; }
    }

    private sealed class JikanAired
    {
        public string? From { get; set; }
    }

    private sealed class JikanStudio
    {
        public string? Name { get; set; }
    }

    private sealed class JikanEpisode
    {
        [JsonPropertyName("mal_id")]
        public int MalId { get; set; }

        public string? Title { get; set; }

        [JsonPropertyName("title_romanji")]
        public string? TitleRomanji { get; set; }

        public string? Aired { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(JikanSearchResponse))]
    [JsonSerializable(typeof(JikanDetailsResponse))]
    [JsonSerializable(typeof(JikanEpisodesResponse))]
    [JsonSerializable(typeof(JikanAnime))]
    private partial class JikanJsonContext : JsonSerializerContext;
}
