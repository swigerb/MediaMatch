using System.Net;
using System.Globalization;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

public sealed partial class OmdbMovieProvider :
    IMovieProvider,
    IProviderStringIdMovieProvider,
    IConfiguredMetadataProvider
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<OmdbMovieProvider> _logger;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;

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

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(GetConfiguration().OmdbApiKey);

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
                        return [];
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
            return await _cache.GetOrCreateAsync(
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
                        throw new InvalidOperationException(
                            $"OMDb returned no data for {movie.ImdbId}.");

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
        if (providerId.StartsWith("tt", StringComparison.OrdinalIgnoreCase) &&
            providerId.Length >= 9 &&
            providerId[2..].All(char.IsDigit))
        {
            movie = new Movie(query, year ?? 0, ImdbId: providerId);
            return true;
        }

        movie = null!;
        return false;
    }

    private ApiConfiguration GetConfiguration() =>
        _liveConfiguration?.Current.Api ?? _config;

    private static bool IsSuccess(string? value) =>
        string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);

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
    }

    private sealed class OmdbSearchResult
    {
        public string? Title { get; set; }
        public string? Year { get; set; }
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
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(OmdbSearchResponse))]
    [JsonSerializable(typeof(OmdbMovieDetail))]
    private partial class OmdbJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
}
