using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Episode/series provider backed by TheTVDB API v4.
/// Requires a valid API key for bearer-token authentication.
/// </summary>
public sealed partial class TvdbEpisodeProvider :
    IEpisodeProvider,
    IProviderIdentity,
    IConfiguredMetadataProvider,
    IExactIdMetadataProvider
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<TvdbEpisodeProvider> _logger;
    private readonly IMetadataRequestContext? _requestContext;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private readonly TimeProvider _timeProvider;

    private string? _bearerToken;
    private string? _authenticatedApiKey;
    private string? _authenticatedPin;
    private DateTimeOffset _tokenExpiresAt;
    private readonly SemaphoreSlim _authLock = new(1, 1);

    /// <inheritdoc />
    public string Name => "TheTVDB";

    /// <inheritdoc />
    public string ProviderId => "tvdb";

    /// <summary>Initializes a new instance of the <see cref="TvdbEpisodeProvider"/> class.</summary>
    /// <param name="http">The HTTP client used for TVDb API requests.</param>
    /// <param name="cache">The metadata cache for storing API responses.</param>
    /// <param name="config">The API configuration containing the TVDb API key.</param>
    /// <param name="logger">The logger instance.</param>
    public TvdbEpisodeProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        ILogger<TvdbEpisodeProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null,
        IMetadataRequestContext? requestContext = null,
        IProviderFailureDiagnostics? failureDiagnostics = null,
        TimeProvider? timeProvider = null)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _liveConfiguration = liveConfiguration;
        _logger = logger;
        _requestContext = requestContext;
        _failureDiagnostics = failureDiagnostics;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Gets a value indicating whether a TVDb API key has been configured.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(GetConfiguration().TvdbApiKey);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.TvdbApiKey))
        {
            _logger.LogDebug("TVDb API key not configured, skipping series search");
            return Array.Empty<SearchResult>();
        }

        var cacheKey = new MetadataCacheKey(
            "tvdb",
            "series-search",
            query,
            GetLanguage(config),
            "2");
        try
        {
            return await _cache.GetOrCreateAsync<IReadOnlyList<SearchResult>>(cacheKey, async token =>
            {
                var url = $"{config.TvdbBaseUrl}/search?query={Uri.EscapeDataString(query)}&type=series";

                _logger.LogDebug("TVDb series search: {Query}", query);

                var response = await GetAuthenticatedAsync(
                    url,
                    config,
                    TvdbEpisodeJsonContext.Default.TvdbResponseListTvdbSearchResult,
                    token).ConfigureAwait(false);
                if (response?.Data is null)
                    return Array.Empty<SearchResult>();

                return response.Data
                    .Where(r => int.TryParse(r?.TvdbId, CultureInfo.InvariantCulture, out _))
                    .Select(r => new SearchResult(
                        Name: r.Name ?? string.Empty,
                        Id: int.Parse(r.TvdbId!, CultureInfo.InvariantCulture),
                        AliasNames: r.Aliases,
                        Status: r.Status,
                        YearRange: r.Year,
                        MediaType: r.Type,
                        PosterUrl: r.ImageUrl))
                    .ToList()
                    .AsReadOnly();
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<SearchResult>>(),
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
                "tvdb_api_key");
            _logger.LogWarning(
                "TVDb authentication failed with HTTP {StatusCode}",
                (int)ex.StatusCode.Value);
            return [];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException)
        {
            _logger.LogWarning("TVDb series search failed: {Failure}", ex.GetType().Name);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(SearchResult series, SortOrder sortOrder = SortOrder.Airdate, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.TvdbApiKey))
        {
            _logger.LogDebug("TVDb API key not configured, skipping episodes lookup");
            return Array.Empty<Episode>();
        }

        var cacheKey = new MetadataCacheKey(
            "tvdb",
            "episodes",
            MetadataCacheKey.SerializeEpisodeIdentity(series.Id, sortOrder),
            GetLanguage(config),
            "2");
        var isPartial = false;
        try
        {
            var cachedEpisodes = await _cache.GetOrCreateAsync<IReadOnlyList<Episode>>(cacheKey, async token =>
            {
            var seasonType = sortOrder switch
            {
                SortOrder.DvdOrder => "dvd",
                SortOrder.AbsoluteNumber => "absolute",
                _ => "default"
            };

            _logger.LogDebug("TVDb fetching episodes for {Series} (order={Order})", series.Name, seasonType);

            var episodes = new List<Episode>();
            int page = 0;

            while (true)
            {
                var url = $"{config.TvdbBaseUrl}/series/{series.Id}/episodes/{seasonType}?page={page}";
                var response = await GetAuthenticatedAsync(
                    url,
                    config,
                    TvdbEpisodeJsonContext.Default.TvdbResponseTvdbEpisodesData,
                    token).ConfigureAwait(false);

                if (response?.Data?.Episodes is null || response.Data.Episodes.Count == 0)
                {
                    // A rate-limited page has no answer. Don't keep a list that stops halfway.
                    isPartial = response is null;
                    break;
                }

                foreach (var ep in response.Data.Episodes)
                {
                    episodes.Add(new Episode(
                        SeriesName: series.Name,
                        Season: ep.SeasonNumber,
                        EpisodeNumber: ep.Number,
                        Title: ep.Name ?? string.Empty,
                        AbsoluteNumber: ep.AbsoluteNumber,
                        Special: ep.SeasonNumber == 0 ? ep.Number : null,
                        AirDate: SimpleDate.TryParse(ep.Aired),
                        SeriesId: series.Id.ToString(CultureInfo.InvariantCulture),
                        SortOrder: sortOrder,
                        Runtime: ep.Runtime,
                        Overview: ep.Overview,
                        ProviderId: ep.Id?.ToString(CultureInfo.InvariantCulture)));
                }

                // TVDb v4 paginates; check if there's more
                if (response.Data.Episodes.Count < 500)
                    break;

                page++;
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
            ttlSelector: _ => MetadataCachePolicy.GetSeriesTtl(
                series.Status,
                TimeSpan.FromMinutes(config.CacheTtlMinutes))).ConfigureAwait(false);
            return cachedEpisodes
                .Select(episode => episode with { SeriesName = series.Name })
                .ToList()
                .AsReadOnly();
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            RecordAuthenticationFailure(ex.StatusCode!.Value);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<SeriesInfo> GetSeriesInfoAsync(SearchResult series, CancellationToken ct = default)
    {
        var config = GetConfiguration();
        if (string.IsNullOrWhiteSpace(config.TvdbApiKey))
        {
            _logger.LogDebug("TVDb API key not configured, skipping series info lookup");
            return new SeriesInfo(
                Name: series.Name, Id: series.Id.ToString(CultureInfo.InvariantCulture),
                Overview: null, Network: null, Status: null, Rating: null,
                Runtime: null, Genres: []);
        }

        var cacheKey = new MetadataCacheKey(
            "tvdb",
            "series-info",
            MetadataCacheKey.SerializeIdentity(series.Id, series.Name),
            GetLanguage(config),
            "2");
        try
        {
            return await _cache.GetOrCreateAsync<SeriesInfo>(cacheKey, async token =>
            {
            var url = $"{config.TvdbBaseUrl}/series/{series.Id}/extended";

            _logger.LogDebug("TVDb series info: {SeriesId}", series.Id);

            var response = await GetAuthenticatedAsync(
                url,
                config,
                TvdbEpisodeJsonContext.Default.TvdbResponseTvdbSeriesDetail,
                token).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"TVDb returned no data for series {series.Id}");

            var detail = response.Data
                ?? throw new InvalidOperationException($"TVDb returned empty data for series {series.Id}");

            var posterUrl = detail.Image;
            var start = SimpleDate.TryParse(detail.FirstAired);
            var end = detail.Status?.Name is "Ended" or "Canceled" ? SimpleDate.TryParse(detail.LastAired) : null;

                return new SeriesInfo(
                    Name: detail.Name ?? series.Name,
                    Id: series.Id.ToString(CultureInfo.InvariantCulture),
                    Overview: detail.Overview,
                    Network: detail.OriginalNetwork?.Name,
                    Status: detail.Status?.Name,
                    Rating: detail.Score,
                    Runtime: detail.AverageRuntime,
                    Genres: detail.Genres?.Select(g => g.Name ?? string.Empty).ToList() ?? [],
                    PosterUrl: posterUrl,
                    StartDate: start,
                    Language: detail.OriginalLanguage,
                    Country: detail.OriginalCountry,
                    YearRange: SeriesInfo.FormatYearRange(start, end),
                    MediaType: series.MediaType,
                    AliasNames: detail.Aliases?.Select(a => a.Name ?? string.Empty).ToList(),
                    ExternalIds: ExternalIds.Create(
                        ExternalIdType.Tvdb,
                        series.Id.ToString(CultureInfo.InvariantCulture)));
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<SeriesInfo>(),
            ttl: TimeSpan.FromMinutes(config.CacheTtlMinutes),
            ct: ct,
            isCacheable: static info => !string.IsNullOrWhiteSpace(info.Id)).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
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

    /// <summary>
    /// Authenticates with TVDb v4 API using the configured API key.
    /// Token is cached for the lifetime of this provider instance.
    /// </summary>
    private async Task EnsureAuthenticatedAsync(
        ApiConfiguration config,
        CancellationToken ct)
    {
        if (HasCurrentToken(config))
            return;

        await _authLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (HasCurrentToken(config))
                return;

            _bearerToken = null;
            var url = $"{config.TvdbBaseUrl}/login";
            var response = await _http.PostAsync(
                url,
                new TvdbLoginRequest
                {
                    Apikey = config.TvdbApiKey,
                    Pin = string.IsNullOrWhiteSpace(config.TvdbPin) ? null : config.TvdbPin
                },
                TvdbEpisodeJsonContext.Default.TvdbLoginRequest,
                TvdbEpisodeJsonContext.Default.TvdbResponseTvdbLoginData,
                ct).ConfigureAwait(false);

            _bearerToken = response?.Data?.Token
                ?? throw new InvalidOperationException("Failed to authenticate with TVDb API");
            _authenticatedApiKey = config.TvdbApiKey;
            _authenticatedPin = config.TvdbPin;
            _tokenExpiresAt = ReadTokenExpiry(_bearerToken) ??
                _timeProvider.GetUtcNow().AddMinutes(50);

            _logger.LogInformation("TVDb authentication successful");
        }
        finally
        {
            _authLock.Release();
        }
    }

    private async Task<T?> GetAuthenticatedAsync<T>(
        string url,
        ApiConfiguration config,
        JsonTypeInfo<T> jsonTypeInfo,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await EnsureAuthenticatedAsync(config, ct).ConfigureAwait(false);
            var rejectedToken = _bearerToken;
            try
            {
                return await _http.GetAsync(
                        url,
                        AuthHeaders(),
                        jsonTypeInfo,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (
                attempt == 0 &&
                ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                await InvalidateTokenAsync(rejectedToken, ct).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("TVDb authentication retry failed.");
    }

    private async Task InvalidateTokenAsync(
        string? rejectedToken,
        CancellationToken ct)
    {
        await _authLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(rejectedToken) &&
                string.Equals(_bearerToken, rejectedToken, StringComparison.Ordinal))
            {
                _bearerToken = null;
                _tokenExpiresAt = default;
            }
        }
        finally
        {
            _authLock.Release();
        }
    }

    private bool HasCurrentToken(ApiConfiguration config) =>
        !string.IsNullOrEmpty(_bearerToken) &&
        string.Equals(_authenticatedApiKey, config.TvdbApiKey, StringComparison.Ordinal) &&
        string.Equals(_authenticatedPin, config.TvdbPin, StringComparison.Ordinal) &&
        _tokenExpiresAt > _timeProvider.GetUtcNow().AddMinutes(1);

    private static DateTimeOffset? ReadTokenExpiry(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2)
            return null;

        try
        {
            var payload = parts[1]
                .Replace('-', '+')
                .Replace('_', '/');
            payload += new string('=', (4 - payload.Length % 4) % 4);
            using var document = JsonDocument.Parse(
                Convert.FromBase64String(payload));
            return document.RootElement.TryGetProperty("exp", out var expiry) &&
                   expiry.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null;
        }
        catch (Exception ex) when (ex is
            FormatException or
            JsonException or
            ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private ApiConfiguration GetConfiguration() => _liveConfiguration?.Current.Api ?? _config;

    private string GetLanguage(ApiConfiguration config) =>
        _requestContext?.Language ?? config.Language;

    private void RecordAuthenticationFailure(HttpStatusCode statusCode)
    {
        _failureDiagnostics?.RecordAuthenticationFailure(
            Name,
            statusCode,
            "tvdb_api_key");
        _logger.LogWarning(
            "TVDb authentication failed with HTTP {StatusCode}",
            (int)statusCode);
    }

    /// <summary>
    /// Builds the Authorization header dictionary used for every TVDb API call after login.
    /// Returns an empty dictionary if no token is yet available so callers don't crash.
    /// </summary>
    private Dictionary<string, string> AuthHeaders()
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(_bearerToken))
            headers["Authorization"] = $"Bearer {_bearerToken}";
        return headers;
    }

    #region TVDb JSON DTOs

    private sealed class TvdbResponse<T>
    {
        public string? Status { get; set; }
        public T? Data { get; set; }
    }

    private sealed class TvdbLoginRequest
    {
        [JsonPropertyName("apikey")]
        public string? Apikey { get; set; }

        [JsonPropertyName("pin")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Pin { get; set; }
    }

    private sealed class TvdbLoginData
    {
        public string? Token { get; set; }
    }

    private sealed class TvdbSearchResult
    {
        [JsonPropertyName("tvdb_id")]
        public string? TvdbId { get; set; }
        [JsonPropertyName("image_url")]
        public string? ImageUrl { get; set; }
        public string? Year { get; set; }
        public string? Type { get; set; }
        public string? Name { get; set; }
        public List<string>? Aliases { get; set; }
        public string? Status { get; set; }
    }

    private sealed class TvdbEpisodesData
    {
        public List<TvdbEpisode>? Episodes { get; set; }
    }

    private sealed class TvdbEpisode
    {
        public int? Id { get; set; }
        public int? Runtime { get; set; }
        public string? Overview { get; set; }
        public int SeasonNumber { get; set; }
        public int Number { get; set; }
        public string? Name { get; set; }
        public string? Aired { get; set; }
        public int? AbsoluteNumber { get; set; }
    }

    private sealed class TvdbSeriesDetail
    {
        public string? Name { get; set; }
        public string? Overview { get; set; }
        public string? Image { get; set; }
        public string? FirstAired { get; set; }
        public string? LastAired { get; set; }
        public string? OriginalCountry { get; set; }
        public string? OriginalLanguage { get; set; }
        public double? Score { get; set; }
        public int? AverageRuntime { get; set; }
        public TvdbNetwork? OriginalNetwork { get; set; }
        public TvdbStatus? Status { get; set; }
        public List<TvdbGenre>? Genres { get; set; }
        public List<TvdbAlias>? Aliases { get; set; }
    }

    private sealed class TvdbNetwork { public string? Name { get; set; } }
    private sealed class TvdbStatus { public string? Name { get; set; } }
    private sealed class TvdbGenre { public string? Name { get; set; } }
    private sealed class TvdbAlias { public string? Name { get; set; } }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(TvdbResponse<List<TvdbSearchResult>>))]
    [JsonSerializable(typeof(TvdbResponse<TvdbEpisodesData>))]
    [JsonSerializable(typeof(TvdbResponse<TvdbSeriesDetail>))]
    [JsonSerializable(typeof(TvdbLoginRequest))]
    [JsonSerializable(typeof(TvdbResponse<TvdbLoginData>))]
    private partial class TvdbEpisodeJsonContext : JsonSerializerContext;

    #endregion
}
