using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Matching;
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
    IProviderIdentity,
    IConfiguredMetadataProvider,
    IExactIdMetadataProvider,
    IProviderStringIdMovieProvider,
    IMediaMetadataProvider
{
    private static readonly string[] FilmTypeIds =
    [
        "Q11424",
        "Q24869",
        "Q202866",
        "Q29168811",
        "Q506240"
    ];
    private const string PreferredRank = "preferred";
    private const string NormalRank = "normal";
    private const float MinimumTitleSimilarity = 0.75f;
    private static readonly Dictionary<string, string> WikidataHeaders = new()
    {
        ["User-Agent"] = ProviderHttpClients.GetUserAgent()
    };
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly IMetadataRequestContext? _requestContext;
    private readonly ILogger<WikidataMovieProvider> _logger;

    /// <inheritdoc />
    public string Name => "Wikidata";

    /// <inheritdoc />
    public string Id => "wikidata";

    /// <inheritdoc />
    public string ProviderId => Id;

    /// <inheritdoc />
    public string DisplayName => "Wikidata";

    /// <inheritdoc />
    public MediaKinds SupportedKinds => MediaKinds.Movie;

    /// <inheritdoc />
    public ProviderAuthMode AuthMode => ProviderAuthMode.Keyless;

    /// <summary>Wikidata public API requests do not require credentials.</summary>
    public bool IsConfigured => true;

    /// <inheritdoc />
    public string AttributionText =>
        "Movie data from Wikidata, available under CC0 1.0 (public domain).";

    /// <inheritdoc />
    public string AttributionUrl => "https://www.wikidata.org/";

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
        ILiveProviderConfiguration? liveConfiguration = null,
        IMetadataRequestContext? requestContext = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(config);
        _http = http;
        _cache = cache;
        _config = config;
        _logger = logger ?? NullLogger<WikidataMovieProvider>.Instance;
        _liveConfiguration = liveConfiguration;
        _requestContext = requestContext;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Movie>> SearchAsync(
        string query,
        int? year = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var normalizedQuery = query.Trim();
        var matches = await SearchMatchesAsync(
                normalizedQuery,
                year,
                ct)
            .ConfigureAwait(false);
        return matches
            .Select(movie => new Movie(
                movie.Title,
                movie.Year,
                TmdbId: ParseTmdbId(movie.TmdbId),
                ImdbId: movie.ImdbId,
                Language: movie.Language,
                ProviderId: movie.Qid,
                ExternalIds: new ExternalIds(
                    ImdbId: movie.ImdbId,
                    TmdbId: movie.TmdbId,
                    WikidataId: movie.Qid)))
            .ToList()
            .AsReadOnly();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Kind != MediaKinds.Movie)
            return [];

        var matches = await SearchMatchesAsync(
                query.Title,
                query.Year,
                ct)
            .ConfigureAwait(false);
        return matches
            .Select(CreateCandidate)
            .ToList()
            .AsReadOnly();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        string providerSeriesId,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Episode>>([]);

    /// <inheritdoc />
    public async Task<MediaCandidate?> LookupByExternalIdAsync(
        ExternalIdType idType,
        string externalId,
        CancellationToken ct = default)
    {
        if (!ExternalIds.TryNormalize(idType, externalId, out var normalized))
            return null;
        if (idType is not ExternalIdType.Wikidata and
            not ExternalIdType.Imdb and
            not ExternalIdType.Tmdb)
        {
            return null;
        }

        var config = GetConfiguration();
        var language = GetRequestLanguage();
        var cacheKey = new MetadataCacheKey(
            "wikidata",
            "movie-external-id",
            MetadataCacheKey.SerializeIdentity(idType.ToString(), normalized),
            language,
            "3");
        try
        {
            var match = await _cache.GetOrCreateAsync(
                cacheKey,
                async token =>
                {
                    IReadOnlyList<string> ids;
                    if (idType == ExternalIdType.Wikidata)
                    {
                        ids = [normalized];
                    }
                    else
                    {
                        var search = await _http.GetAsync(
                                BuildExternalIdSearchUrl(
                                    config.WikidataBaseUrl,
                                    idType,
                                    normalized,
                                    language),
                                WikidataHeaders,
                                WikidataJsonContext.Default.WikidataQueryResponse,
                                token)
                            .ConfigureAwait(false);
                        ids = search?.Query?.Search?
                            .Select(result => result.Title)
                            .Where(WikidataProviderId.IsWellFormed)
                            .Select(value => NormalizeQid(value!))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Take(20)
                            .ToList() ?? [];
                    }

                    if (ids.Count == 0)
                        return null;

                    var response = await GetEntitiesAsync(ids, config, token)
                        .ConfigureAwait(false);
                    if (response.Entities is null)
                        return null;

                    foreach (var qid in ids)
                    {
                        if (!TryGetEntity(response.Entities, qid, out var entity) ||
                            !IsFilm(entity) ||
                            !HasExternalId(entity, idType, normalized))
                        {
                            continue;
                        }

                        return MapEntity(
                            qid,
                            entity,
                            searchResult: null,
                            normalizedQuery: string.Empty,
                            requestedYear: null,
                            searchIndex: 0);
                    }

                    return null;
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<WikidataMovieMatch?>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static mapped => mapped is not null)
                .ConfigureAwait(false);
            if (match is null)
                return null;

            return CreateCandidate(
                (await ResolveCountriesAsync([match], config, ct)
                    .ConfigureAwait(false))[0]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Wikidata external ID lookup failed for {IdType}={ExternalId}",
                idType,
                normalized);
            return null;
        }
    }

    private async Task<IReadOnlyList<WikidataMovieMatch>> SearchMatchesAsync(
        string query,
        int? year,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var normalizedQuery = query.Trim();
        var config = GetConfiguration();
        var language = GetRequestLanguage();
        var cacheKey = new MetadataCacheKey(
            "wikidata",
            "movie-search",
            MetadataCacheKey.SerializeIdentity(normalizedQuery, year),
            language,
            "3");
        try
        {
            var matches = await _cache.GetOrCreateAsync(
                cacheKey,
                async token =>
                {
                    var searchUrl = BuildSearchUrl(
                        config.WikidataBaseUrl,
                        normalizedQuery,
                        language);
                    var search = await _http.GetAsync(
                            searchUrl,
                            WikidataHeaders,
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
                        return Array.Empty<WikidataMovieMatch>();

                    var entities = await GetEntitiesAsync(
                            candidateIds,
                            config,
                            token)
                        .ConfigureAwait(false);
                    if (entities.Entities is null)
                        return Array.Empty<WikidataMovieMatch>();

                    var searchById = search!.Search!
                        .Where(candidate => WikidataProviderId.IsWellFormed(candidate.Id))
                        .GroupBy(candidate => candidate.Id!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(
                            group => group.Key,
                            group => group.First(),
                            StringComparer.OrdinalIgnoreCase);
                    var results = new List<WikidataMovieMatch>();
                    for (var index = 0; index < candidateIds.Length; index++)
                    {
                        var candidateId = candidateIds[index];
                        if (!entities.Entities.TryGetValue(candidateId, out var entity) ||
                            !IsFilm(entity))
                        {
                            continue;
                        }

                        searchById.TryGetValue(candidateId, out var searchResult);
                        var mapped = MapEntity(
                            candidateId,
                            entity,
                            searchResult,
                            normalizedQuery,
                            year,
                            index);
                        if (mapped.TitleSimilarity >= MinimumTitleSimilarity)
                            results.Add(mapped);
                    }

                    return results
                        .GroupBy(movie => movie.Qid, StringComparer.OrdinalIgnoreCase)
                        .Select(group => group.First())
                        .OrderByDescending(movie => movie.TitleSimilarity)
                        .ThenBy(movie => movie.YearRank)
                        .ThenBy(movie => movie.YearDistance)
                        .ThenBy(movie => movie.SearchIndex)
                        .ToList()
                        .AsReadOnly();
                },
                MetadataCacheJsonSerializerContext
                    .GetTypeInfo<IReadOnlyList<WikidataMovieMatch>>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static results => results.Count > 0)
                .ConfigureAwait(false);
            return await ResolveCountriesAsync(matches, config, ct)
                .ConfigureAwait(false);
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
                WikidataHeaders,
                WikidataJsonContext.Default.WikidataEntitiesResponse,
                ct)
            .ConfigureAwait(false) ??
            new WikidataEntitiesResponse();
    }

    private async Task<IReadOnlyList<WikidataMovieMatch>> ResolveCountriesAsync(
        IReadOnlyList<WikidataMovieMatch> matches,
        ApiConfiguration config,
        CancellationToken ct)
    {
        var countryIds = matches
            .Select(match => match.CountryQid)
            .Where(WikidataProviderId.IsWellFormed)
            .Select(qid => qid!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(qid => qid, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (countryIds.Length == 0)
            return matches;

        var countries = await GetCountryCodesAsync(countryIds, config, ct)
            .ConfigureAwait(false);
        if (countries.Count == 0)
            return matches;

        return matches
            .Select(match =>
                match.CountryQid is not null &&
                countries.TryGetValue(match.CountryQid, out var country)
                    ? match with { Country = country }
                    : match)
            .ToList()
            .AsReadOnly();
    }

    private async Task<IReadOnlyDictionary<string, string>> GetCountryCodesAsync(
        IReadOnlyList<string> countryIds,
        ApiConfiguration config,
        CancellationToken ct)
    {
        var cacheKey = new MetadataCacheKey(
            "wikidata",
            "country-iso-map",
            MetadataCacheKey.SerializeIdentity(
                string.Join('|', countryIds)),
            "en",
            "1");
        var valueType = MetadataCacheJsonSerializerContext
            .GetTypeInfo<Dictionary<string, string>>();
        try
        {
            var cached = await _cache.GetOrCreateAsync(
                    cacheKey,
                    static _ => Task.FromResult(
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)),
                    valueType,
                    ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                    ct: ct,
                    isCacheable: static mapping => mapping is { Count: > 0 })
                .ConfigureAwait(false);
            if (cached.Count > 0)
                return cached;

            var response = await GetEntitiesAsync(countryIds, config, ct)
                .ConfigureAwait(false);
            var entities = response.Entities;
            if (entities is null)
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var countryId in countryIds)
            {
                if (!TryGetEntity(entities, countryId, out var entity))
                    continue;

                var isoCode = GetStringClaim(entity, "P297");
                if (isoCode is { Length: 2 })
                    mapping[countryId] = isoCode.ToUpperInvariant();
            }

            if (mapping.Count == 0)
                return mapping;

            return await _cache.GetOrCreateAsync(
                    cacheKey,
                    _ => Task.FromResult(mapping),
                    valueType,
                    ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                    ct: ct,
                    isCacheable: static value => value is { Count: > 0 })
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Wikidata country mapping failed for {CountryIds}",
                string.Join(", ", countryIds));
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private ApiConfiguration GetConfiguration() =>
        _liveConfiguration?.Current.Api ?? _config;

    private string GetRequestLanguage()
    {
        var language = _requestContext?.Language;
        return string.IsNullOrWhiteSpace(language) ? "en" : language.Trim();
    }

    private static string BuildSearchUrl(
        string baseUrl,
        string query,
        string language)
    {
        var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var escapedLanguage = Uri.EscapeDataString(language);
        return $"{baseUrl}{separator}action=wbsearchentities" +
            $"&format=json&type=item&language={escapedLanguage}" +
            $"&uselang={escapedLanguage}&limit=20" +
            $"&search={Uri.EscapeDataString(query)}";
    }

    private static string BuildExternalIdSearchUrl(
        string baseUrl,
        ExternalIdType idType,
        string externalId,
        string language)
    {
        var property = idType switch
        {
            ExternalIdType.Imdb => "P345",
            ExternalIdType.Tmdb => "P4947",
            _ => throw new ArgumentOutOfRangeException(
                nameof(idType),
                idType,
                "External-ID search requires IMDb or TMDb.")
        };
        var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var escapedLanguage = Uri.EscapeDataString(language);
        return $"{baseUrl}{separator}action=query&list=search&format=json" +
            $"&uselang={escapedLanguage}&srnamespace=0&srlimit=20" +
            $"&srsearch={Uri.EscapeDataString($"haswbstatement:{property}={externalId}")}";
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
            .Any(value => FilmTypeIds.Contains(
                value,
                StringComparer.OrdinalIgnoreCase));

    private static WikidataMovieMatch MapEntity(
        string qid,
        WikidataEntity entity,
        WikidataSearchResult? searchResult,
        string normalizedQuery,
        int? requestedYear,
        int searchIndex)
    {
        var years = GetYears(entity);
        var titles = GetTitles(entity, searchResult);
        var canonicalTitle = GetCanonicalTitle(entity);
        var allTitles = canonicalTitle is null
            ? titles
            : titles.Prepend(canonicalTitle).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var titleSimilarity = allTitles.Count == 0 || normalizedQuery.Length == 0
            ? 1f
            : allTitles.Max(title => TitleSimilarity.Compare(normalizedQuery, title));
        var selectedTitle = normalizedQuery.Length == 0
            ? canonicalTitle ?? allTitles.FirstOrDefault()
            : allTitles
                .OrderByDescending(title => TitleSimilarity.Compare(normalizedQuery, title))
                .ThenBy(title => title, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        var selectedYear = requestedYear.HasValue && years.Contains(requestedYear.Value)
            ? requestedYear.Value
            : requestedYear.HasValue
                ? years
                    .OrderBy(year => Math.Abs(year - requestedYear.Value))
                    .ThenBy(year => year)
                    .FirstOrDefault()
                : years.DefaultIfEmpty(0).Min();
        var yearDistance = requestedYear.HasValue && years.Count > 0
            ? years.Min(year => Math.Abs(year - requestedYear.Value))
            : int.MaxValue;
        var yearRank = requestedYear.HasValue
            ? yearDistance switch
            {
                0 => 0,
                <= 1 => 1,
                int.MaxValue => 3,
                _ => 2
            }
            : 0;
        var title = selectedTitle ?? canonicalTitle ?? qid;
        var aliases = allTitles
            .Where(candidate => !candidate.Equals(
                title,
                StringComparison.OrdinalIgnoreCase))
            .ToList();

        return new WikidataMovieMatch(
            qid,
            title,
            canonicalTitle ?? title,
            selectedYear,
            GetStringClaim(entity, "P345"),
            GetTmdbId(entity)?.ToString(CultureInfo.InvariantCulture),
            GetLanguage(entity),
            null,
            GetCountryQid(entity),
            aliases,
            searchIndex,
            titleSimilarity,
            yearRank,
            yearDistance);
    }

    private static MediaCandidate CreateCandidate(WikidataMovieMatch match) =>
        new(
            match.Qid,
            match.Title,
            MediaKinds.Movie,
            PremiereYear: match.Year > 0 ? match.Year : null,
            Country: match.Country,
            Ids: new ExternalIds(
                ImdbId: match.ImdbId,
                TmdbId: match.TmdbId,
                WikidataId: match.Qid),
            Aliases: match.Aliases,
            ProviderSource: "wikidata");

    private static int? ParseTmdbId(string? tmdbId) =>
        int.TryParse(
            tmdbId,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var id) &&
        id > 0
            ? id
            : null;

    private static bool HasExternalId(
        WikidataEntity entity,
        ExternalIdType idType,
        string externalId) =>
        idType switch
        {
            ExternalIdType.Wikidata => true,
            ExternalIdType.Imdb => string.Equals(
                GetStringClaim(entity, "P345"),
                externalId,
                StringComparison.OrdinalIgnoreCase),
            ExternalIdType.Tmdb => GetTmdbId(entity)?
                .ToString(CultureInfo.InvariantCulture)
                .Equals(externalId, StringComparison.Ordinal) == true,
            _ => false
        };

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

    private static string? GetCountryQid(WikidataEntity entity) =>
        GetEntityClaims(entity, "P495")
            .Select(GetClaimValue)
            .Where(value => value.ValueKind == JsonValueKind.Object)
            .Select(value => GetStringProperty(value, "id"))
            .Where(WikidataProviderId.IsWellFormed)
            .Select(NormalizeQid)
            .FirstOrDefault();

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

    private sealed class WikidataQueryResponse
    {
        public WikidataQuery? Query { get; set; }
    }

    private sealed class WikidataQuery
    {
        public List<WikidataQueryResult>? Search { get; set; }
    }

    private sealed class WikidataQueryResult
    {
        public string? Title { get; set; }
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

    internal sealed record WikidataMovieMatch(
        string Qid,
        string Title,
        string CanonicalTitle,
        int Year,
        string? ImdbId,
        string? TmdbId,
        string? Language,
        string? Country,
        string? CountryQid,
        IReadOnlyList<string> Aliases,
        int SearchIndex,
        float TitleSimilarity,
        int YearRank,
        int YearDistance);

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(WikidataSearchResponse))]
    [JsonSerializable(typeof(WikidataQueryResponse))]
    [JsonSerializable(typeof(WikidataEntitiesResponse))]
    private partial class WikidataJsonContext : JsonSerializerContext;
}
