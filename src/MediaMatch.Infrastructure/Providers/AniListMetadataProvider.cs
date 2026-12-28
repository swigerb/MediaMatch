using System.Globalization;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Keyless anime metadata backed by AniList's public GraphQL API.</summary>
public sealed partial class AniListMetadataProvider :
    IMediaMetadataProvider,
    IEpisodeProvider,
    IExactIdMetadataProvider
{
    // A malformed or unusually long relation chain must not consume one
    // GraphQL request per season indefinitely.
    private const int MaximumSeasonWalkDepth = 5;

    private const string SearchQuery = """
        query MediaSearch($search: String) {
          Page(perPage: 10) {
            media(search: $search, type: ANIME) {
              ...AnimeFields
            }
          }
        }
        fragment AnimeFields on Media {
          id
          idMal
          title { romaji english native }
          synonyms
          seasonYear
          startDate { year month day }
          episodes
          format
          status
          countryOfOrigin
          studios(isMain: true) { nodes { name } }
          description(asHtml: false)
          relations {
            edges {
              relationType
              node { id idMal format type seasonYear title { romaji english native } }
            }
          }
          streamingEpisodes { title }
        }
        """;

    private const string DetailQuery = """
        query MediaDetail($id: Int, $idMal: Int) {
          Media(id: $id, idMal: $idMal, type: ANIME) {
            id
            idMal
            title { romaji english native }
            synonyms
            seasonYear
            startDate { year month day }
            episodes
            format
            status
            countryOfOrigin
            studios(isMain: true) { nodes { name } }
            description(asHtml: false)
            relations {
              edges {
                relationType
                node { id idMal format type seasonYear title { romaji english native } }
              }
            }
            streamingEpisodes { title }
          }
        }
        """;

    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly AppSettings _settings;
    private readonly JikanMetadataProvider _jikan;
    private readonly ILogger<AniListMetadataProvider> _logger;

    public AniListMetadataProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        AppSettings settings,
        JikanMetadataProvider jikan,
        ILogger<AniListMetadataProvider> logger)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _settings = settings;
        _jikan = jikan;
        _logger = logger;
    }

    public string Id => "anilist";

    public string DisplayName => "AniList";

    public string Name => DisplayName;

    public MediaKinds SupportedKinds => MediaKinds.Anime;

    public ProviderAuthMode AuthMode => ProviderAuthMode.Keyless;

    public bool IsConfigured => true;

    public string AttributionText => "Anime data provided by the AniList public API.";

    public string AttributionUrl => "https://anilist.co/";

    public async Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Title);
        var key = new MetadataCacheKey(
            Id,
            "anime-search",
            MetadataCacheKey.SerializeIdentity(
                query.Title,
                _settings.AnimeTitleLanguage),
            query.Season?.ToString(CultureInfo.InvariantCulture) ?? "none",
            "2");

        try
        {
            var response = await _cache.GetOrCreateAsync(
                key,
                async token =>
                {
                    var result = await PostAsync(
                            new AniListSearchRequest(
                                SearchQuery,
                                new AniListSearchVariables(query.Title.Trim())),
                            AniListJsonContext.Default.AniListSearchRequest,
                            token)
                        .ConfigureAwait(false);
                    return result ?? new AniListResponse();
                },
                AniListJsonContext.Default.AniListResponse,
                ttl: MetadataCachePolicy.SearchTtl,
                ct: ct,
                isCacheable: result =>
                    result.Data?.Page?.Media is { Count: > 0 } &&
                    !HasErrors(result))
                .ConfigureAwait(false);
            if (response.Data?.Page?.Media is not { Count: > 0 } || HasErrors(response))
                return [];

            var candidates = new List<MediaCandidate>();
            foreach (var anime in response.Data.Page.Media)
            {
                ct.ThrowIfCancellationRequested();
                var resolved = await ResolveSeasonAsync(
                        anime,
                        query.Season.GetValueOrDefault(1),
                        ct)
                    .ConfigureAwait(false);
                if (resolved is not null)
                {
                    var candidate = CreateCandidate(
                        resolved,
                        query.Season.GetValueOrDefault(1),
                        anime);
                    if (!string.IsNullOrWhiteSpace(candidate.Title))
                        candidates.Add(candidate);
                }
            }

            return candidates.AsReadOnly();
        }
        catch (Exception ex) when (
            ex is HttpRequestException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "AniList search failed for {Query}", query.Title);
            return [];
        }
    }

    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        string providerSeriesId,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        if (!TryParseSeriesId(
                providerSeriesId,
                out var aniListId,
                out var malId,
                out var season))
        {
            return [];
        }

        if (malId is null or <= 0)
        {
            var anime = await FetchDetailAsync(aniListId, null, ct).ConfigureAwait(false);
            malId = anime?.IdMal;
        }

        if (malId is null or <= 0)
        {
            _logger.LogWarning(
                "AniList series {AniListId} has no MAL ID for episode enrichment",
                aniListId);
            return [];
        }

        var episodes = await _jikan
            .GetEpisodesAsync($"{malId.Value}@{season}", order, ct)
            .ConfigureAwait(false);
        return episodes
            .Select(episode => episode with
            {
                Season = season,
                SeriesId = FormatSeriesId(aniListId, malId, season)
            })
            .ToList()
            .AsReadOnly();
    }

    public async Task<MediaCandidate?> LookupByExternalIdAsync(
        ExternalIdType idType,
        string externalId,
        CancellationToken ct = default)
    {
        if (idType is not ExternalIdType.AniList and not ExternalIdType.Mal ||
            !ExternalIds.TryNormalize(idType, externalId, out var normalized) ||
            !long.TryParse(
                normalized,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsedId))
        {
            return null;
        }

        var anime = await FetchDetailAsync(
                idType == ExternalIdType.AniList ? parsedId : null,
                idType == ExternalIdType.Mal ? parsedId : null,
                ct)
            .ConfigureAwait(false);
        return anime is null ? null : CreateCandidate(anime, 1);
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
        long? malId = series.ExternalIds?.MalId is { } malIdText &&
            long.TryParse(
                malIdText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsedMal)
            ? parsedMal
            : null;
        return await GetEpisodesAsync(
                FormatSeriesId(series.Id, malId, 1),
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
                ExternalIdType.AniList,
                series.Id.ToString(CultureInfo.InvariantCulture),
                ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"AniList returned no data for anime ID {series.Id}.");
        return JikanMetadataProvider.CreateSeriesInfo(candidate);
    }

    private string BaseUrl => _config.AniListBaseUrl.TrimEnd('/');

    private async Task<AniListAnime?> ResolveSeasonAsync(
        AniListAnime anime,
        int requestedSeason,
        CancellationToken ct)
    {
        var currentSeason = AnimeMetadataSupport.GetSeason(Title(anime));
        if (requestedSeason == currentSeason)
            return anime;
        if (requestedSeason < currentSeason)
            return null;
        if (requestedSeason - currentSeason > MaximumSeasonWalkDepth)
        {
            _logger.LogWarning(
                "AniList season walk for {AniListId} exceeds the {MaxDepth}-hop limit",
                anime.Id,
                MaximumSeasonWalkDepth);
            return null;
        }

        var current = anime;
        for (var season = currentSeason + 1; season <= requestedSeason; season++)
        {
            var sequel = current.Relations?.Edges?
                .FirstOrDefault(edge =>
                    edge.RelationType.Equals("SEQUEL", StringComparison.OrdinalIgnoreCase) &&
                    edge.Node is { Type: "ANIME" } &&
                    edge.Node.Format is "TV" or "TV_SHORT");
            if (sequel?.Node is null)
                return null;

            var sequelAnime = await FetchDetailAsync(sequel.Node.Id, null, ct)
                .ConfigureAwait(false);
            if (sequelAnime is null)
                return null;
            current = sequelAnime;
        }

        return current;
    }

    private async Task<AniListAnime?> FetchDetailAsync(
        long? id,
        long? idMal,
        CancellationToken ct)
    {
        if (id is null && idMal is null)
            return null;

        var key = new MetadataCacheKey(
            Id,
            "anime-details",
            MetadataCacheKey.SerializeIdentity(id, idMal),
            "none",
            "1");
        return await _cache.GetOrCreateAsync(
                key,
                async token =>
                {
                    var response = await PostAsync(
                            new AniListDetailRequest(
                                DetailQuery,
                                new AniListDetailVariables(id, idMal)),
                            AniListJsonContext.Default.AniListDetailRequest,
                            token)
                        .ConfigureAwait(false);
                    return response is null || HasErrors(response)
                        ? null
                        : response.Data?.Media;
                },
                AniListJsonContext.Default.AniListAnime,
                ttl: MetadataCachePolicy.SearchTtl,
                ct: ct,
                isCacheable: static anime => anime is not null,
                ttlSelector: static anime => MetadataCachePolicy.GetSeriesTtl(
                    anime?.Status,
                    MetadataCachePolicy.MaximumTtl))
            .ConfigureAwait(false);
    }

    private Task<AniListResponse?> PostAsync<TRequest>(
        TRequest request,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<TRequest> requestType,
        CancellationToken ct) =>
        _http.PostAsync(
            BaseUrl,
            request,
            requestType,
            AniListJsonContext.Default.AniListResponse,
            ct);

    private bool HasErrors(AniListResponse response)
    {
        if (response.Errors is not { Count: > 0 })
            return false;

        _logger.LogWarning(
            "AniList GraphQL returned errors: {Errors}",
            string.Join("; ", response.Errors.Select(error => error.Message)));
        return true;
    }

    private MediaCandidate CreateCandidate(
        AniListAnime anime,
        int season,
        AniListAnime? displaySource = null)
    {
        var title = Title(anime);
        var displayTitle = season > 1
            ? Title(displaySource ?? anime)
            : title;
        if (string.IsNullOrWhiteSpace(displayTitle))
            displayTitle = title;
        var id = anime.Id.ToString(CultureInfo.InvariantCulture);
        var ids = new ExternalIds(
            AniListId: id,
            MalId: anime.IdMal?.ToString(CultureInfo.InvariantCulture));
        var aliases = new List<string?>
        {
            anime.Title?.English,
            anime.Title?.Romaji,
            anime.Title?.Native,
            displaySource?.Title?.English,
            displaySource?.Title?.Romaji,
            displaySource?.Title?.Native
        };
        aliases.AddRange(anime.Synonyms ?? []);
        aliases.AddRange(displaySource?.Synonyms ?? []);
        return new MediaCandidate(
            id,
            displayTitle,
            MediaKinds.Anime,
            ProviderSeriesId: FormatSeriesId(anime.Id, anime.IdMal, season),
            PremiereYear: anime.SeasonYear ?? anime.StartDate?.Year,
            Country: anime.CountryOfOrigin,
            NetworkOrStudio: anime.Studios?.Nodes?
                .Select(studio => studio.Name)
                .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)),
            Status: anime.Status,
            ShortOverview: AnimeMetadataSupport.PlainText(anime.Description),
            Ids: ids,
            Aliases: AnimeMetadataSupport.Aliases(aliases.ToArray()),
            ProviderSource: Id);
    }

    private string Title(AniListAnime anime) =>
        AnimeMetadataSupport.ResolveTitle(
            _settings,
            anime.Title?.English,
            anime.Title?.Romaji,
            anime.Title?.Native);

    private static string FormatSeriesId(
        long aniListId,
        long? malId,
        int season) =>
        $"{aniListId}:{malId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty}:{season}";

    private static bool TryParseSeriesId(
        string value,
        out long aniListId,
        out long? malId,
        out int season)
    {
        aniListId = 0;
        malId = null;
        season = 1;
        var parts = (value ?? string.Empty).Split(':');
        if (parts.Length >= 1 &&
            long.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out aniListId) &&
            aniListId > 0)
        {
            if (parts.Length >= 2 &&
                long.TryParse(
                    parts[1],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedMal))
            {
                malId = parsedMal;
            }
            if (parts.Length >= 3 &&
                int.TryParse(
                    parts[2],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedSeason) &&
                parsedSeason > 0)
            {
                season = parsedSeason;
            }
            return true;
        }

        return false;
    }

    private sealed record AniListSearchRequest(
        string Query,
        AniListSearchVariables Variables);

    private sealed record AniListSearchVariables(string Search);

    private sealed record AniListDetailRequest(
        string Query,
        AniListDetailVariables Variables);

    private sealed record AniListDetailVariables(long? Id, long? IdMal);

    private sealed class AniListResponse
    {
        public AniListData? Data { get; set; }
        public List<AniListError>? Errors { get; set; }
    }

    private sealed class AniListData
    {
        public AniListPage? Page { get; set; }
        public AniListAnime? Media { get; set; }
    }

    private sealed class AniListPage
    {
        public List<AniListAnime>? Media { get; set; }
    }

    private sealed class AniListError
    {
        public string Message { get; set; } = string.Empty;
    }

    private sealed class AniListAnime
    {
        public long Id { get; set; }
        public long? IdMal { get; set; }
        public AniListTitle? Title { get; set; }
        public List<string>? Synonyms { get; set; }
        public int? SeasonYear { get; set; }
        public AniListDate? StartDate { get; set; }
        public int? Episodes { get; set; }
        public string? Format { get; set; }
        public string? Status { get; set; }
        public string? CountryOfOrigin { get; set; }
        public AniListStudios? Studios { get; set; }
        public string? Description { get; set; }
        public AniListRelations? Relations { get; set; }
        public List<AniListStreamingEpisode>? StreamingEpisodes { get; set; }
    }

    private sealed class AniListTitle
    {
        public string? Romaji { get; set; }
        public string? English { get; set; }
        public string? Native { get; set; }
    }

    private sealed class AniListDate
    {
        public int? Year { get; set; }
        public int? Month { get; set; }
        public int? Day { get; set; }
    }

    private sealed class AniListStudios
    {
        public List<AniListStudio>? Nodes { get; set; }
    }

    private sealed class AniListStudio
    {
        public string Name { get; set; } = string.Empty;
    }

    private sealed class AniListRelations
    {
        public List<AniListRelationEdge>? Edges { get; set; }
    }

    private sealed class AniListRelationEdge
    {
        public string RelationType { get; set; } = string.Empty;
        public AniListRelationNode? Node { get; set; }
    }

    private sealed class AniListRelationNode
    {
        public long Id { get; set; }
        public long? IdMal { get; set; }
        public string? Format { get; set; }
        public string? Type { get; set; }
        public int? SeasonYear { get; set; }
        public AniListTitle? Title { get; set; }
    }

    private sealed class AniListStreamingEpisode
    {
        public string? Title { get; set; }
    }

    // GraphQL names are case-sensitive. "Query" instead of "query" is an HTTP 400, and a null ID is
    // a filter of its own, so unset variables must be left out.
    [JsonSourceGenerationOptions(
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(AniListSearchRequest))]
    [JsonSerializable(typeof(AniListDetailRequest))]
    [JsonSerializable(typeof(AniListResponse))]
    [JsonSerializable(typeof(AniListAnime))]
    private partial class AniListJsonContext : JsonSerializerContext;
}
