using System.Globalization;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Artwork provider backed by The Movie Database (TMDb) API v3.
/// Retrieves posters, backdrops, and season art for both TV series and movies.
/// </summary>
public sealed partial class TmdbArtworkProvider : IArtworkProvider
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<TmdbArtworkProvider> _logger;

    /// <inheritdoc />
    public string Name => "TMDB";

    /// <summary>Initializes a new instance of the <see cref="TmdbArtworkProvider"/> class.</summary>
    /// <param name="http">The HTTP client used for TMDb API requests.</param>
    /// <param name="cache">The metadata cache for storing API responses.</param>
    /// <param name="config">The API configuration containing the TMDb API key.</param>
    /// <param name="logger">The logger instance.</param>
    public TmdbArtworkProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        ILogger<TmdbArtworkProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _liveConfiguration = liveConfiguration;
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether a TMDb API key has been configured.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(GetConfiguration().TmdbApiKey);

    /// <inheritdoc />
    public async Task<int?> FindTmdbIdAsync(ExternalIds? ids, bool isSeries, CancellationToken ct = default)
    {
        if (int.TryParse(ids?.TmdbId, NumberStyles.None, CultureInfo.InvariantCulture, out var known))
            return known;

        var config = GetConfiguration();
        if (ids is null || string.IsNullOrWhiteSpace(config.TmdbApiKey))
            return null;

        return await FindAsync(ids.ImdbId, "imdb_id").ConfigureAwait(false) ??
            await FindAsync(ids.TvdbId, "tvdb_id").ConfigureAwait(false);

        async Task<int?> FindAsync(string? externalId, string source)
        {
            if (string.IsNullOrWhiteSpace(externalId))
                return null;

            var response = await _http.GetAsync(
                $"{config.TmdbBaseUrl}/find/{Uri.EscapeDataString(externalId)}" +
                $"?api_key={config.TmdbApiKey}&external_source={source}",
                TmdbArtworkJsonContext.Default.TmdbFindResponse,
                ct).ConfigureAwait(false);
            return (isSeries ? response?.TvResults : response?.MovieResults)?.FirstOrDefault()?.Id;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Artwork>> GetArtworkAsync(int tmdbId, ArtworkType? type = null, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.TmdbApiKey))
        {
            _logger.LogDebug("TMDb API key not configured, skipping TV artwork lookup");
            return Array.Empty<Artwork>();
        }

        var cacheKey = new MetadataCacheKey(
            "tmdb",
            "tv-artwork",
            $"{tmdbId.ToString(CultureInfo.InvariantCulture)}:{type}",
            config.Language,
            "1");
        return await _cache.GetOrCreateAsync<IReadOnlyList<Artwork>>(cacheKey, async token =>
        {
            var url = $"{config.TmdbBaseUrl}/tv/{tmdbId}/images?api_key={config.TmdbApiKey}";

            _logger.LogDebug("TMDb TV artwork: {SeriesId}", tmdbId);

            var response = await _http.GetAsync(
                url,
                TmdbArtworkJsonContext.Default.TmdbImagesResponse,
                token).ConfigureAwait(false);
            return MapArtwork(response, type, config);
        },
        MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Artwork>>(),
        ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
        ct: ct,
        isCacheable: static artwork => artwork.Count > 0).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Artwork>> GetMovieArtworkAsync(int tmdbId, ArtworkType? type = null, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.TmdbApiKey))
        {
            _logger.LogDebug("TMDb API key not configured, skipping movie artwork lookup");
            return Array.Empty<Artwork>();
        }

        var cacheKey = new MetadataCacheKey(
            "tmdb",
            "movie-artwork",
            $"{tmdbId.ToString(CultureInfo.InvariantCulture)}:{type}",
            config.Language,
            "1");
        return await _cache.GetOrCreateAsync<IReadOnlyList<Artwork>>(cacheKey, async token =>
        {
            var url = $"{config.TmdbBaseUrl}/movie/{tmdbId}/images?api_key={config.TmdbApiKey}";

            _logger.LogDebug("TMDb movie artwork: {MovieId}", tmdbId);

            var response = await _http.GetAsync(
                url,
                TmdbArtworkJsonContext.Default.TmdbImagesResponse,
                token).ConfigureAwait(false);
            return MapArtwork(response, type, config);
        },
        MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Artwork>>(),
        ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
        ct: ct,
        isCacheable: static artwork => artwork.Count > 0).ConfigureAwait(false);
    }

    private IReadOnlyList<Artwork> MapArtwork(
        TmdbImagesResponse? response,
        ArtworkType? typeFilter,
        ApiConfiguration config)
    {
        if (response is null)
            return Array.Empty<Artwork>();

        var artwork = new List<Artwork>();

        if (response.Posters is not null)
        {
            artwork.AddRange(Rank(response.Posters, config.Language, textFree: false).Select(img => new Artwork(
                Url: $"{config.TmdbImageBaseUrl}{img.FilePath}",
                Type: ArtworkType.Poster,
                Language: img.Iso639_1,
                Rating: img.VoteAverage,
                Width: img.Width,
                Height: img.Height)));
        }

        if (response.Backdrops is not null)
        {
            artwork.AddRange(Rank(response.Backdrops, config.Language, textFree: true).Select(img => new Artwork(
                Url: $"{config.TmdbImageBaseUrl}{img.FilePath}",
                Type: ArtworkType.Fanart,
                Language: img.Iso639_1,
                Rating: img.VoteAverage,
                Width: img.Width,
                Height: img.Height)));
        }

        if (response.Logos is not null)
        {
            artwork.AddRange(Rank(response.Logos, config.Language, textFree: false).Select(img => new Artwork(
                Url: $"{config.TmdbImageBaseUrl}{img.FilePath}",
                Type: ArtworkType.Clearlogo,
                Language: img.Iso639_1,
                Rating: img.VoteAverage,
                Width: img.Width,
                Height: img.Height)));
        }

        if (typeFilter.HasValue)
            return artwork.Where(a => a.Type == typeFilter.Value).ToList().AsReadOnly();

        return artwork.AsReadOnly();
    }

    /// <summary>
    /// Puts the best image first: posters in the user's language, and backgrounds without text.
    /// Images that rank the same keep the order of TMDb, which has the most popular first.
    /// </summary>
    private static IEnumerable<TmdbImage> Rank(IEnumerable<TmdbImage> images, string language, bool textFree)
    {
        var preferred = language.Split('-')[0];
        return images
            .Where(image => !string.IsNullOrWhiteSpace(image.FilePath))
            .OrderBy(image => image.Iso639_1 switch
            {
                null or "" => textFree ? 0 : 3,
                var code when code.Equals(preferred, StringComparison.OrdinalIgnoreCase) => 1,
                "en" => 2,
                _ => 4
            });
    }

    private ApiConfiguration GetConfiguration() => _liveConfiguration?.Current.Api ?? _config;

    #region TMDb JSON DTOs

    private sealed class TmdbFindResponse
    {
        [JsonPropertyName("movie_results")]
        public List<TmdbFindResult>? MovieResults { get; set; }
        [JsonPropertyName("tv_results")]
        public List<TmdbFindResult>? TvResults { get; set; }
    }

    private sealed class TmdbFindResult
    {
        public int Id { get; set; }
    }

    private sealed class TmdbImagesResponse
    {
        public List<TmdbImage>? Posters { get; set; }
        public List<TmdbImage>? Backdrops { get; set; }
        public List<TmdbImage>? Logos { get; set; }
    }

    private sealed class TmdbImage
    {
        [JsonPropertyName("file_path")]
        public string? FilePath { get; set; }
        [JsonPropertyName("iso_639_1")]
        public string? Iso639_1 { get; set; }
        [JsonPropertyName("vote_average")]
        public double? VoteAverage { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(TmdbImagesResponse))]
    [JsonSerializable(typeof(TmdbFindResponse))]
    private partial class TmdbArtworkJsonContext : JsonSerializerContext;

    #endregion
}
