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

public partial class OmdbMovieProvider :
    IMovieProvider,
    IProviderIdentity,
    IProviderStringIdMovieProvider,
    IConfiguredMetadataProvider
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<OmdbMovieProvider> _logger;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private string? _rejectedApiKey;

    public OmdbMovieProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        ILogger<OmdbMovieProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _logger = logger;
        _liveConfiguration = liveConfiguration;
        _failureDiagnostics = failureDiagnostics;
    }

    public string Name => "OMDb";

    /// <inheritdoc />
    public string ProviderId => "omdb";

    public bool IsConfigured
    {
        get
        {
            var apiKey = GetConfiguration().OmdbApiKey;
            return !string.IsNullOrWhiteSpace(apiKey) &&
                !string.Equals(
                    apiKey,
                    Volatile.Read(ref _rejectedApiKey),
                    StringComparison.Ordinal);
        }
    }

    public async Task<IReadOnlyList<Movie>> SearchAsync(
        string query,
        int? year = null,
        CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.OmdbApiKey))
            return [];

        var cacheKey = new MetadataCacheKey(
            "omdb",
            "movie-search",
            MetadataCacheKey.SerializeIdentity(query, year),
            config.Language,
            "1");
        try
        {
            return await _cache.GetOrCreateAsync<IReadOnlyList<Movie>>(
                cacheKey,
                async token =>
                {
                    var yearQuery = year.HasValue ? $"&y={year.Value}" : string.Empty;
                    var url =
                        $"{config.OmdbBaseUrl}/?apikey={Uri.EscapeDataString(config.OmdbApiKey)}" +
                        $"&type=movie&s={Uri.EscapeDataString(query)}{yearQuery}";
                    var response = await _http
                        .GetAsync(url, OmdbJsonContext.Default.OmdbSearchResponse, token)
                        .ConfigureAwait(false);
                    if (!IsSuccess(response?.Response))
                    {
                        LogProviderError(response?.Error);
                        return [];
                    }
                    return response!.Search
                        .Select(result => new Movie(
                            result.Title ?? string.Empty,
                            ParseYear(result.Year),
                            ImdbId: result.ImdbId))
                        .ToList()
                        .AsReadOnly();
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Movie>>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static results => results.Count > 0).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _failureDiagnostics?.RecordAuthenticationFailure(
                Name,
                ex.StatusCode!.Value,
                "omdb_api_key");
            _logger.LogWarning(
                "OMDb authentication failed with HTTP {StatusCode}",
                (int)ex.StatusCode.Value);
            return [];
        }
    }

    public async Task<MovieInfo> GetMovieInfoAsync(
        Movie movie,
        CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.OmdbApiKey))
        {
            return new MovieInfo(
                movie.Name,
                movie.Year,
                null,
                movie.ImdbId,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []);
        }
        if (string.IsNullOrWhiteSpace(movie.ImdbId))
            throw new ArgumentException("Movie must have an IMDb ID.", nameof(movie));

        var cacheKey = new MetadataCacheKey(
            "omdb",
            "movie-info",
            movie.ImdbId,
            config.Language,
            "1");
        try
        {
            return await _cache.GetOrCreateAsync<MovieInfo>(
                cacheKey,
                async token =>
                {
                    var url =
                        $"{config.OmdbBaseUrl}/?apikey={Uri.EscapeDataString(config.OmdbApiKey)}" +
                        $"&type=movie&i={Uri.EscapeDataString(movie.ImdbId)}&plot=full";
                    var response = await _http
                        .GetAsync(url, OmdbJsonContext.Default.OmdbMovieDetail, token)
                        .ConfigureAwait(false);
                    if (response is null || !IsSuccess(response.Response))
                    {
                        LogProviderError(response?.Error);
                        return CreateEmptyMovieInfo(movie);
                    }

                    var year = ParseYear(response.Year);
                    return new MovieInfo(
                        response.Title ?? movie.Name,
                        year > 0 ? year : movie.Year,
                        TmdbId: null,
                        ImdbId: response.ImdbId ?? movie.ImdbId,
                        Overview: response.Plot,
                        Tagline: null,
                        PosterUrl: response.Poster is "N/A" ? null : response.Poster,
                        Rating: ParseDouble(response.ImdbRating),
                        Runtime: ParseRuntime(response.Runtime),
                        Certification: response.Rated is "N/A" ? null : response.Rated,
                        Genres: ParseList(response.Genre),
                        Cast: ParseList(response.Actors)
                            .Select(name => new Person(name))
                            .ToList(),
                        Crew: ParseList(response.Director)
                            .Select(name => new Person(name, Department: "Directing", Job: "Director"))
                            .ToList(),
                        OriginalLanguage: response.Language,
                        ExternalIds: ExternalIds.Create(
                            ExternalIdType.Imdb,
                            response.ImdbId ?? movie.ImdbId));
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<MovieInfo>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static info => !string.IsNullOrWhiteSpace(info.ImdbId)).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _failureDiagnostics?.RecordAuthenticationFailure(
                Name,
                ex.StatusCode!.Value,
                "omdb_api_key");
            _logger.LogWarning(
                "OMDb authentication failed with HTTP {StatusCode}",
                (int)ex.StatusCode.Value);
            return new MovieInfo(
                movie.Name,
                movie.Year,
                null,
                movie.ImdbId,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []);
        }
    }

    public bool TryCreateMovieFromId(
        string query,
        int? year,
        string providerId,
        out Movie movie)
    {
        if (ImdbProviderId.IsWellFormed(providerId))
        {
            movie = new Movie(
                query,
                year ?? 0,
                ImdbId: ImdbProviderId.Normalize(providerId));
            return true;
        }

        movie = null!;
        return false;
    }

    /// <summary>Searches OMDb for series, returning IMDb identities used by unified matching.</summary>
    public async Task<IReadOnlyList<OmdbSeriesMatch>> SearchSeriesAsync(
        string query,
        CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.OmdbApiKey) || string.IsNullOrWhiteSpace(query))
            return [];

        var cacheKey = new MetadataCacheKey(
            "omdb",
            "series-search",
            query,
            config.Language,
            "2");
        try
        {
            return await _cache.GetOrCreateAsync<IReadOnlyList<OmdbSeriesMatch>>(
                cacheKey,
                async token =>
                {
                    var url =
                        $"{config.OmdbBaseUrl}/?apikey={Uri.EscapeDataString(config.OmdbApiKey)}" +
                        $"&type=series&s={Uri.EscapeDataString(query)}";
                    var response = await _http.GetAsync(
                            url,
                            OmdbJsonContext.Default.OmdbSearchResponse,
                            token)
                        .ConfigureAwait(false);
                    if (!IsSuccess(response?.Response))
                    {
                        LogProviderError(response?.Error);
                        return [];
                    }

                    return (response!.Search ?? [])
                        .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.ImdbId))
                        .Select(item => new OmdbSeriesMatch(
                            item.Title ?? string.Empty,
                            item.ImdbId!,
                            ParseYear(item.Year),
                            Available(item.Year),
                            Available(item.Type),
                            Available(item.Poster)))
                        .ToList()
                        .AsReadOnly();
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<OmdbSeriesMatch>>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static results => results.Count > 0).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            RecordAuthenticationFailure(ex.StatusCode!.Value);
            return [];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            _logger.LogWarning("OMDb series search failed: {Failure}", ex.GetType().Name);
            return [];
        }
    }

    /// <summary>Loads one season's episode list by the series IMDb identifier.</summary>
    public async Task<IReadOnlyList<Episode>> GetSeasonEpisodesAsync(
        string seriesImdbId,
        string seriesName,
        int season,
        CancellationToken ct = default)
    {
        if (!TryNormalizeSeriesImdbId(seriesImdbId, out seriesImdbId))
            return [];

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(season);
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.OmdbApiKey))
            return [];

        var cacheKey = new MetadataCacheKey(
            "omdb",
            "season-episodes",
            MetadataCacheKey.SerializeIdentity(seriesImdbId, season),
            config.Language,
            "2");
        try
        {
            return await _cache.GetOrCreateAsync<IReadOnlyList<Episode>>(
                cacheKey,
                async token =>
                {
                    var url =
                        $"{config.OmdbBaseUrl}/?apikey={Uri.EscapeDataString(config.OmdbApiKey)}" +
                        $"&i={Uri.EscapeDataString(seriesImdbId)}&Season={season}";
                    var response = await _http.GetAsync(
                            url,
                            OmdbJsonContext.Default.OmdbSeasonDetail,
                            token)
                        .ConfigureAwait(false);
                    if (!IsSuccess(response?.Response))
                    {
                        LogProviderError(response?.Error);
                        return [];
                    }

                    return (response!.Episodes ?? [])
                        .Where(item => item is not null && ParsePositiveInt(item.Episode, 0) > 0)
                        .Select(item => new Episode(
                            response.Title ?? seriesName,
                            item.Season ?? season,
                            ParsePositiveInt(item.Episode, 0),
                            item.Title ?? string.Empty,
                            AirDate: SimpleDate.TryParse(item.Released),
                            SeriesId: seriesImdbId,
                            ExternalIds: ExternalIds.Create(
                                ExternalIdType.Imdb,
                                item.ImdbId),
                            Runtime: ParseRuntime(item.Runtime),
                            Rating: ParseDouble(item.ImdbRating),
                            Overview: Available(item.Plot),
                            ProviderId: Available(item.ImdbId)))
                        .OrderBy(item => item.EpisodeNumber)
                        .ToList()
                        .AsReadOnly();
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Episode>>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static results => results.Count > 0).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            RecordAuthenticationFailure(ex.StatusCode!.Value);
            return [];
        }
    }

    /// <summary>Loads all OMDb seasons, issuing one request per available season.</summary>
    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        string seriesImdbId,
        SortOrder sortOrder = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        if (!TryNormalizeSeriesImdbId(seriesImdbId, out seriesImdbId))
            return [];

        var detail = await GetSeriesInfoAsync(seriesImdbId, ct).ConfigureAwait(false);
        if (detail?.SeasonCount is not int totalSeasons)
            return [];

        var episodes = new List<Episode>();
        for (var season = 1; season <= totalSeasons; season++)
        {
            episodes.AddRange(
                await GetSeasonEpisodesAsync(
                    seriesImdbId,
                    detail.Name,
                    season,
                    ct).ConfigureAwait(false));
        }

        return sortOrder == SortOrder.AbsoluteNumber
            ? episodes.OrderBy(item => item.Season).ThenBy(item => item.EpisodeNumber)
                .ToList()
                .AsReadOnly()
            : episodes.OrderBy(item => item.AirDate).ThenBy(item => item.EpisodeNumber)
                .ToList()
                .AsReadOnly();
    }

    /// <summary>Loads a single episode by series title and season/episode number.</summary>
    public async Task<Episode?> GetEpisodeAsync(
        string seriesTitle,
        int season,
        int episode,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(seriesTitle);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(season);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episode);
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.OmdbApiKey))
            return null;

        var url =
            $"{config.OmdbBaseUrl}/?apikey={Uri.EscapeDataString(config.OmdbApiKey)}" +
            $"&t={Uri.EscapeDataString(seriesTitle)}&Season={season}&Episode={episode}&type=episode";
        try
        {
            var response = await _http.GetAsync(
                    url,
                    OmdbJsonContext.Default.OmdbEpisodeDetail,
                    ct)
                .ConfigureAwait(false);
            if (!IsSuccess(response?.Response))
            {
                LogProviderError(response?.Error);
                return null;
            }

            return new Episode(
                response!.SeriesTitle ?? seriesTitle,
                ParsePositiveInt(response.Season, season),
                ParsePositiveInt(response.Episode, episode),
                response.Title ?? string.Empty,
                AirDate: SimpleDate.TryParse(response.Released),
                SeriesId: response.SeriesId ?? seriesTitle,
                ExternalIds: ExternalIds.Create(
                    ExternalIdType.Imdb,
                    response.ImdbId),
                Runtime: ParseRuntime(response.Runtime),
                Rating: ParseDouble(response.ImdbRating),
                Overview: Available(response.Plot),
                ProviderId: Available(response.ImdbId));
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            RecordAuthenticationFailure(ex.StatusCode!.Value);
            return null;
        }
    }

    internal async Task<SeriesInfo?> GetSeriesInfoAsync(
        string seriesImdbId,
        CancellationToken ct = default)
    {
        if (!TryNormalizeSeriesImdbId(seriesImdbId, out seriesImdbId))
            return null;

        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.OmdbApiKey))
            return null;

        var cacheKey = new MetadataCacheKey("omdb", "series-info", seriesImdbId, config.Language, "1");
        try
        {
            return await _cache.GetOrCreateAsync<SeriesInfo?>(
                cacheKey,
                async token =>
                {
                    var url =
                        $"{config.OmdbBaseUrl}/?apikey={Uri.EscapeDataString(config.OmdbApiKey)}" +
                        $"&i={Uri.EscapeDataString(seriesImdbId)}&type=series&plot=full";
                    var detail = await _http.GetAsync(url, OmdbJsonContext.Default.OmdbSeriesDetail, token)
                        .ConfigureAwait(false);
                    if (detail is null || !IsSuccess(detail.Response))
                    {
                        LogProviderError(detail?.Error);
                        return null;
                    }

                    return new SeriesInfo(
                        Available(detail.Title) ?? seriesImdbId,
                        seriesImdbId,
                        Available(detail.Plot),
                        Available(detail.Network) ?? Available(detail.Production),
                        Available(detail.Status),
                        ParseDouble(detail.ImdbRating),
                        ParseRuntime(detail.Runtime),
                        ParseList(detail.Genre),
                        PosterUrl: Available(detail.Poster),
                        StartDate: SimpleDate.TryParse(detail.Released),
                        ImdbId: seriesImdbId,
                        Language: Available(detail.Language),
                        Country: Available(detail.Country),
                        EpisodeCount: ParseCount(detail.TotalEpisodes),
                        ExternalIds: ExternalIds.Create(ExternalIdType.Imdb, detail.ImdbId ?? seriesImdbId),
                        YearRange: Available(detail.Year),
                        MediaType: Available(detail.Type),
                        SeasonCount: ParseCount(detail.TotalSeasons),
                        Votes: ParseCount(detail.ImdbVotes));
                },
                MetadataCacheJsonSerializerContext.GetTypeInfo<SeriesInfo?>(),
                ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
                ct: ct,
                isCacheable: static info => info is not null).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            RecordAuthenticationFailure(ex.StatusCode!.Value);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            _logger.LogWarning("OMDb series detail lookup failed: {Failure}", ex.GetType().Name);
            return null;
        }
    }

    private ApiConfiguration GetConfiguration() =>
        _liveConfiguration?.Current.Api ?? _config;

    private static bool TryNormalizeSeriesImdbId(
        string? value,
        out string seriesImdbId)
    {
        if (!ImdbProviderId.IsWellFormed(value))
        {
            seriesImdbId = string.Empty;
            return false;
        }

        seriesImdbId = ImdbProviderId.Normalize(value!);
        return true;
    }

    private static bool IsSuccess(string? value) =>
        string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);

    private static string? Available(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Equals("N/A", StringComparison.OrdinalIgnoreCase)
            ? null
            : value.Trim();

    private static int? ParseCount(string? value) =>
        int.TryParse(value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var count) && count > 0
            ? count
            : null;

    private static int ParsePositiveInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
        number > 0
            ? number
            : fallback;

    private void LogProviderError(string? error)
    {
        if (string.Equals(error, "Request limit reached!", StringComparison.OrdinalIgnoreCase))
            _logger.LogWarning("OMDb daily request limit was reached");
        else if (error?.Contains("Invalid API key", StringComparison.OrdinalIgnoreCase) == true)
        {
            Volatile.Write(
                ref _rejectedApiKey,
                GetConfiguration().OmdbApiKey);
            _logger.LogWarning("OMDb rejected the configured API key");
        }
        else if (!string.IsNullOrWhiteSpace(error))
            _logger.LogWarning("OMDb returned an unsuccessful provider response");
    }

    private void RecordAuthenticationFailure(HttpStatusCode statusCode)
    {
        Volatile.Write(
            ref _rejectedApiKey,
            GetConfiguration().OmdbApiKey);
        _failureDiagnostics?.RecordAuthenticationFailure(
            Name,
            statusCode,
            "omdb_api_key");
        _logger.LogWarning(
            "OMDb authentication failed with HTTP {StatusCode}",
            (int)statusCode);
    }

    private static MovieInfo CreateEmptyMovieInfo(Movie movie) =>
        new(
            movie.Name,
            movie.Year,
            null,
            movie.ImdbId,
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            [],
            []);

    private static int ParseYear(string? value) =>
        int.TryParse(
            value?.Split('–', '-').FirstOrDefault(),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var year)
            ? year
            : 0;

    private static double? ParseDouble(string? value) =>
        double.TryParse(
            value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var number)
            ? number
            : null;

    private static int? ParseRuntime(string? value) =>
        int.TryParse(
            value?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
            out var minutes)
            ? minutes
            : null;

    private static IReadOnlyList<string> ParseList(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == "N/A"
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private sealed class OmdbSearchResponse
    {
        public IReadOnlyList<OmdbSearchResult> Search { get; set; } = [];
        public string? Response { get; set; }
        public string? Error { get; set; }
    }

    private sealed class OmdbSearchResult
    {
        public string? Title { get; set; }
        public string? Year { get; set; }
        public string? Type { get; set; }
        public string? Poster { get; set; }
        [JsonPropertyName("imdbID")]
        public string? ImdbId { get; set; }
    }

    private sealed class OmdbMovieDetail
    {
        public string? Title { get; set; }
        public string? Year { get; set; }
        [JsonPropertyName("imdbID")]
        public string? ImdbId { get; set; }
        public string? Rated { get; set; }
        public string? Runtime { get; set; }
        public string? Genre { get; set; }
        public string? Director { get; set; }
        public string? Actors { get; set; }
        public string? Plot { get; set; }
        public string? Language { get; set; }
        public string? Poster { get; set; }
        public string? ImdbRating { get; set; }
        public string? Awards { get; set; }
        public string? Response { get; set; }
        public string? Error { get; set; }
    }

    private sealed class OmdbSeasonDetail
    {
        public string? Title { get; set; }
        public string? Season { get; set; }
        public IReadOnlyList<OmdbSeasonEpisode>? Episodes { get; set; }
        public string? Response { get; set; }
        public string? Error { get; set; }
    }

    private sealed class OmdbSeasonEpisode
    {
        public string? Runtime { get; set; }
        public string? ImdbRating { get; set; }
        public string? Plot { get; set; }
        public string? Title { get; set; }
        public string? Released { get; set; }
        public string? Episode { get; set; }
        public int? Season { get; set; }
        [JsonPropertyName("imdbID")]
        public string? ImdbId { get; set; }
    }

    private sealed class OmdbEpisodeDetail
    {
        public string? Runtime { get; set; }
        public string? ImdbRating { get; set; }
        public string? Plot { get; set; }
        public string? Title { get; set; }
        public string? Released { get; set; }
        public string? Season { get; set; }
        public string? Episode { get; set; }
        public string? SeriesTitle { get; set; }
        [JsonPropertyName("seriesID")]
        public string? SeriesId { get; set; }
        [JsonPropertyName("imdbID")]
        public string? ImdbId { get; set; }
        public string? Response { get; set; }
        public string? Error { get; set; }
    }

    private sealed class OmdbSeriesDetail
    {
        public string? Title { get; set; }
        public string? Type { get; set; }
        public string? Year { get; set; }
        public string? Released { get; set; }
        public string? Status { get; set; }
        public string? Country { get; set; }
        public string? Production { get; set; }
        public string? Network { get; set; }
        public string? ImdbVotes { get; set; }
        public string? TotalEpisodes { get; set; }
        [JsonPropertyName("imdbID")]
        public string? ImdbId { get; set; }
        public string? Runtime { get; set; }
        public string? Genre { get; set; }
        public string? Plot { get; set; }
        public string? Language { get; set; }
        public string? Poster { get; set; }
        public string? ImdbRating { get; set; }
        public string? TotalSeasons { get; set; }
        public string? Response { get; set; }
        public string? Error { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(OmdbSearchResponse))]
    [JsonSerializable(typeof(OmdbMovieDetail))]
    [JsonSerializable(typeof(OmdbSeasonDetail))]
    [JsonSerializable(typeof(OmdbEpisodeDetail))]
    [JsonSerializable(typeof(OmdbSeriesDetail))]
    private partial class OmdbJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
}

/// <summary>A series match returned by OMDb.</summary>
public sealed record OmdbSeriesMatch(
    string Title, string ImdbId, int Year, string? YearRange = null, string? MediaType = null, string? PosterUrl = null);
