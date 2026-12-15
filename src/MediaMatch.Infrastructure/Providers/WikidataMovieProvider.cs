using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Movie identity provider backed by the unauthenticated Wikidata Action API.</summary>
public sealed partial class WikidataMovieProvider :
    IMovieProvider,
    IConfiguredMetadataProvider,
    IExactIdMetadataProvider,
    IProviderStringIdMovieProvider
{
    private const string FilmTypeId = "Q11424";
    private const string PreferredRank = "preferred";
    private const string NormalRank = "normal";
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<WikidataMovieProvider> _logger;

    /// <inheritdoc />
    public string Name => "Wikidata";

    /// <summary>Wikidata public API requests do not require credentials.</summary>
    public bool IsConfigured => true;

    /// <inheritdoc />
    public bool TryCreateMovieFromId(
        string query,
        int? year,
        string providerId,
        out Movie movie)
    {
        if (!WikidataProviderId.IsCanonical(providerId))
        {
            movie = null!;
            return false;
        }

        movie = new Movie(query, year ?? 0, ProviderId: providerId);
        return true;
    }

    /// <summary>Initializes a keyless Wikidata movie provider.</summary>
    public WikidataMovieProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        ILogger<WikidataMovieProvider>? logger = null,
        ILiveProviderConfiguration? liveConfiguration = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(config);
        _http = http;
        _cache = cache;
        _config = config;
        _logger = logger ?? NullLogger<WikidataMovieProvider>.Instance;
        _liveConfiguration = liveConfiguration;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Movie>> SearchAsync(
        string query,
        int? year = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var normalizedQuery = query.Trim();
        var config = GetConfiguration();
        var cacheKey = new MetadataCacheKey(
            "wikidata",
            "movie-search",
            MetadataCacheKey.SerializeIdentity(normalizedQuery, year),
            "en",
            "1");

        try
        {
            return await _cache.GetOrCreateAsync(
                cacheKey,
                async token =>
                {
                    var searchUrl = BuildSearchUrl(config.WikidataBaseUrl, normalizedQuery);
                    var search = await _http.GetAsync(
                            searchUrl,
                            WikidataJsonContext.Default.WikidataSearchResponse,
                            token)
                        .ConfigureAwait(false);
                    var candidateIds = search?.Search?
                        .Select(candidate => candidate.Id)
                        .Where(WikidataProviderId.IsWellFormed)
                        .Select(id => id!)
                        .Select(NormalizeQid)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray() ?? [];
                    if (candidateIds.Length == 0)
                        return Array.Empty<Movie>();

                    var entities = await GetEntitiesAsync(
                            candidateIds,
                            config,
                            token)
                        .ConfigureAwait(false);
                    if (entities.Entities is null)
                        return Array.Empty<Movie>();

                    var searchById = search!.Search!
                        .Where(candidate => WikidataProviderId.IsWellFormed(candidate.Id))
                        .GroupBy(candidate => candidate.Id!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(
                            group => group.Key,
                            group => group.First(),
                            StringComparer.OrdinalIgnoreCase);
                    var results = new List<Movie>();
                    foreach (var candidateId in candidateIds)
                    {
                        if (!entities.Entities.TryGetValue(candidateId, out var entity) ||
                            !IsFilm(entity))
                        {
                            continue;
                        }

                        var years = GetYears(entity);
                        if (year.HasValue && !years.Contains(year.Value))
                            continue;

                        searchById.TryGetValue(candidateId, out var searchResult);
                        var titles = GetTitles(entity, searchResult);
                        if (!titles.Any(title => TitlesEqual(title, normalizedQuery)))
                            continue;

                        var matchingTitle = titles.FirstOrDefault(
                            title => TitlesEqual(title, normalizedQuery))
                            ?? GetCanonicalTitle(entity)
                            ?? normalizedQuery;
                        results.Add(new Movie(
                            matchingTitle,
                            year.HasValue ? year.Value : years.DefaultIfEmpty(0).Min(),
                            TmdbId: GetTmdbId(entity),
                            ImdbId: GetStringClaim(entity, "P345"),
                            Language: GetLanguage(entity),
                            ProviderId: candidateId,
                            ExternalIds: new ExternalIds(
                                ImdbId: GetStringClaim(entity, "P345"),
                                TmdbId: GetTmdbId(entity)?.ToString(CultureInfo.InvariantCulture),
                                WikidataId: candidateId)));
                    }

                    return (IReadOnlyList<Movie>)results
                        .GroupBy(movie => movie.ProviderId, StringComparer.OrdinalIgnoreCase)
                        .Select(group => group.First())
                        .ToList()
                        .AsReadOnly();
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Movie>>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static results => results.Count > 0).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Wikidata movie search failed for {Query}",
                normalizedQuery);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<MovieInfo> GetMovieInfoAsync(
        Movie movie,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(movie);
        if (!WikidataProviderId.IsWellFormed(movie.ProviderId))
            throw new ArgumentException("Movie must have a Wikidata QID.", nameof(movie));

        var qid = NormalizeQid(movie.ProviderId!);
        var config = GetConfiguration();
        var cacheKey = new MetadataCacheKey(
            "wikidata",
            "movie-info",
            MetadataCacheKey.SerializeIdentity(qid, movie.Name),
            "en",
            "1");

        return await _cache.GetOrCreateAsync(
            cacheKey,
            async token =>
            {
                var response = await GetEntitiesAsync(
                        [qid],
                        config,
                        token)
                    .ConfigureAwait(false);
                if (response.Entities is null ||
                    !TryGetEntity(response.Entities, qid, out var entity) ||
                    !IsFilm(entity))
                {
                    throw new InvalidOperationException(
                        $"Wikidata returned no film data for {qid}.");
                }

                var years = GetYears(entity);
                var title = GetCanonicalTitle(entity) ?? movie.Name;
                var imdbId = GetStringClaim(entity, "P345");
                var tmdbId = GetTmdbId(entity);
                return new MovieInfo(
                    Name: title,
                    Year: years.DefaultIfEmpty(movie.Year).Min(),
                    TmdbId: tmdbId ?? movie.TmdbId,
                    ImdbId: imdbId ?? movie.ImdbId,
                    Overview: null,
                    Tagline: null,
                    PosterUrl: null,
                    Rating: null,
                    Runtime: null,
                    Certification: null,
                    Genres: [],
                    Cast: [],
                    Crew: [],
                    OriginalLanguage: GetLanguage(entity) ?? movie.Language,
                    OriginalTitle: title,
                    ProviderId: qid,
                    ExternalIds: new ExternalIds(
                        ImdbId: imdbId,
                        TmdbId: tmdbId?.ToString(CultureInfo.InvariantCulture),
                        WikidataId: qid));
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<MovieInfo>(),
            ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
            ct: ct,
            isCacheable: static info =>
                !string.IsNullOrWhiteSpace(info.ProviderId) &&
                !string.IsNullOrWhiteSpace(info.Name)).ConfigureAwait(false);
    }

    private async Task<WikidataEntitiesResponse> GetEntitiesAsync(
        IReadOnlyList<string> ids,
        ApiConfiguration config,
        CancellationToken ct)
    {
        var url = BuildEntitiesUrl(config.WikidataBaseUrl, ids);
        return await _http.GetAsync(
                url,
                WikidataJsonContext.Default.WikidataEntitiesResponse,
                ct)
            .ConfigureAwait(false) ??
            new WikidataEntitiesResponse();
    }

    private ApiConfiguration GetConfiguration() =>
        _liveConfiguration?.Current.Api ?? _config;

    private static string BuildSearchUrl(string baseUrl, string query)
    {
        var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{baseUrl}{separator}action=wbsearchentities" +
            "&format=json&type=item&language=en&uselang=en&limit=20" +
            $"&search={Uri.EscapeDataString(query)}";
    }

    private static string BuildEntitiesUrl(
        string baseUrl,
        IReadOnlyList<string> ids)
    {
        var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{baseUrl}{separator}action=wbgetentities" +
            "&format=json&props=labels%7Caliases%7Cclaims&language=en" +
            "&languages=en%7Cmul" +
            $"&ids={Uri.EscapeDataString(string.Join('|', ids))}";
    }

    private static bool IsFilm(WikidataEntity entity) =>
        GetEntityClaims(entity, "P31")
            .Select(GetClaimValue)
            .Where(value => value.ValueKind == JsonValueKind.Object)
            .Select(value => GetStringProperty(value, "id"))
            .Any(value => value.Equals(FilmTypeId, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<int> GetYears(WikidataEntity entity) =>
        GetEntityClaims(entity, "P577")
            .Select(GetClaimValue)
            .Where(value => value.ValueKind == JsonValueKind.Object)
            .Select(ParseYear)
            .Where(year => year > 0)
            .Distinct()
            .OrderBy(year => year)
            .ToList();

    private static IReadOnlyList<string> GetTitles(
        WikidataEntity entity,
        WikidataSearchResult? searchResult)
    {
        var titles = new List<string>();
        titles.AddRange(GetStringClaims(entity, "P1476"));
        titles.AddRange(GetStructuredClaims(entity, "P1476", "text"));
        titles.AddRange(entity.Labels?.Values
            .Select(label => label.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!) ?? []);
        titles.AddRange(entity.Aliases?.Values
            .SelectMany(alias => alias)
            .Select(alias => alias.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!) ?? []);
        if (!string.IsNullOrWhiteSpace(searchResult?.Label))
            titles.Add(searchResult.Label);
        if (searchResult?.Aliases is not null)
            titles.AddRange(searchResult.Aliases.Where(alias => !string.IsNullOrWhiteSpace(alias)));
        return titles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? GetCanonicalTitle(WikidataEntity entity)
    {
        var structuredTitles = GetStructuredClaims(entity, "P1476", "text");
        var englishStructured = GetStructuredClaims(entity, "P1476", "text", "en")
            .FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(englishStructured))
            return englishStructured;
        if (entity.Labels?.TryGetValue("en", out var english) == true &&
            !string.IsNullOrWhiteSpace(english.Value))
        {
            return english.Value;
        }

        return structuredTitles.FirstOrDefault(title => !string.IsNullOrWhiteSpace(title)) ??
            entity.Labels?.Values
                .Select(label => label.Value)
                .FirstOrDefault(title => !string.IsNullOrWhiteSpace(title));
    }

    private static string? GetLanguage(WikidataEntity entity)
    {
        var titleClaims = GetEntityClaims(entity, "P1476");
        return titleClaims
            .Select(GetClaimValue)
            .Where(value => value.ValueKind == JsonValueKind.Object)
            .Select(value => GetStringProperty(value, "language"))
            .FirstOrDefault(language => !string.IsNullOrWhiteSpace(language)) ??
            (entity.Labels?.ContainsKey("en") == true ? "en" : null);
    }

    private static string? GetStringClaim(WikidataEntity entity, string property) =>
        GetStringClaims(entity, property).FirstOrDefault(
            value => !string.IsNullOrWhiteSpace(value));

    private static int? GetTmdbId(WikidataEntity entity)
    {
        foreach (var value in GetStringClaims(entity, "P4947"))
        {
            if (int.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var id) &&
                id > 0)
            {
                return id;
            }
        }

        return null;
    }

    private static IReadOnlyList<string> GetStringClaims(
        WikidataEntity entity,
        string property) =>
        GetEntityClaims(entity, property)
            .Select(GetClaimValue)
            .Where(value => value.ValueKind == JsonValueKind.String)
            .Select(value => value.GetString())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToList();

    private static IReadOnlyList<string> GetStructuredClaims(
        WikidataEntity entity,
        string property,
        string field,
        string? language = null) =>
        GetEntityClaims(entity, property)
            .Select(GetClaimValue)
            .Where(value => value.ValueKind == JsonValueKind.Object)
            .Where(value =>
                language is null ||
                GetStringProperty(value, "language").Equals(
                    language,
                    StringComparison.OrdinalIgnoreCase))
            .Select(value => GetStringProperty(value, field))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();

    private static IReadOnlyList<WikidataClaim> GetEntityClaims(
        WikidataEntity entity,
        string property)
    {
        if (entity.Claims?.TryGetValue(property, out var claims) != true ||
            claims is null)
            return [];

        return claims
            .Where(claim => !string.Equals(
                claim.Rank,
                "deprecated",
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(claim => claim.Rank switch
            {
                PreferredRank => 0,
                NormalRank => 1,
                _ => 2
            })
            .Where(claim =>
                claim.MainSnak?.SnakType is null ||
                claim.MainSnak.SnakType.Equals("value", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static JsonElement GetClaimValue(WikidataClaim claim) =>
        claim.MainSnak?.DataValue?.Value ?? default;

    private static string GetStringProperty(JsonElement value, string property) =>
        value.TryGetProperty(property, out var propertyValue) &&
        propertyValue.ValueKind == JsonValueKind.String
            ? propertyValue.GetString() ?? string.Empty
            : string.Empty;

    private static int ParseYear(JsonElement value)
    {
        if (!value.TryGetProperty("precision", out var precisionValue) ||
            !precisionValue.TryGetInt32(out var precision) ||
            precision < 9)
        {
            return 0;
        }

        var time = GetStringProperty(value, "time");
        var span = time.AsSpan().TrimStart('+');
        return span.Length >= 4 &&
            int.TryParse(
                span[..4],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var year)
            ? year
            : 0;
    }

    private static bool TitlesEqual(string left, string right) =>
        string.Equals(
            NormalizeTitle(left),
            NormalizeTitle(right),
            StringComparison.Ordinal);

    private static string NormalizeTitle(string value) =>
        string.Concat(value
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant));

    private static string NormalizeQid(string value) =>
        WikidataProviderId.Normalize(value);

    private static bool TryGetEntity(
        IReadOnlyDictionary<string, WikidataEntity> entities,
        string qid,
        out WikidataEntity entity)
    {
        foreach (var candidate in entities)
        {
            if (candidate.Key.Equals(qid, StringComparison.OrdinalIgnoreCase))
            {
                entity = candidate.Value;
                return true;
            }
        }

        entity = null!;
        return false;
    }

    private sealed class WikidataSearchResponse
    {
        public List<WikidataSearchResult>? Search { get; set; }
    }

    private sealed class WikidataSearchResult
    {
        public string? Id { get; set; }
        public string? Label { get; set; }
        public List<string>? Aliases { get; set; }
    }

    private sealed class WikidataEntitiesResponse
    {
        public Dictionary<string, WikidataEntity>? Entities { get; set; }
    }

    private sealed class WikidataEntity
    {
        public Dictionary<string, WikidataTerm>? Labels { get; set; }
        public Dictionary<string, List<WikidataTerm>>? Aliases { get; set; }
        public Dictionary<string, List<WikidataClaim>>? Claims { get; set; }
    }

    private sealed class WikidataTerm
    {
        public string? Value { get; set; }
        public string? Language { get; set; }
    }

    private sealed class WikidataClaim
    {
        public string? Rank { get; set; }
        public WikidataSnak? MainSnak { get; set; }
    }

    private sealed class WikidataSnak
    {
        public string? SnakType { get; set; }
        public WikidataDataValue? DataValue { get; set; }
    }

    private sealed class WikidataDataValue
    {
        public JsonElement Value { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(WikidataSearchResponse))]
    [JsonSerializable(typeof(WikidataEntitiesResponse))]
    private partial class WikidataJsonContext : JsonSerializerContext;
}
