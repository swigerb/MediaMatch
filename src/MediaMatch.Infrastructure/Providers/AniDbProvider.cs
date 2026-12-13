using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Episode/series provider backed by the AniDB HTTP API.
/// Enforces AniDB's strict rate limit of ≤1 request per 2 seconds.
/// Uses XML parsing since AniDB returns XML responses.
/// </summary>
public sealed class AniDbProvider : IAniDbProvider
{
    private readonly HttpClient _http;
    private readonly MetadataCache _cache;
    private readonly AniDbConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<AniDbProvider> _logger;

    private readonly SemaphoreSlim _rateLimitGate = new(1, 1);
    private DateTimeOffset _lastRequestTime = DateTimeOffset.MinValue;
    private static readonly TimeSpan MaximumRetryAfter = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public string Name => "AniDB";

    /// <summary>Initializes a new instance of the <see cref="AniDbProvider"/> class.</summary>
    /// <param name="http">The HTTP client used for AniDB API requests.</param>
    /// <param name="cache">The metadata cache for storing API responses.</param>
    /// <param name="config">The AniDB-specific configuration.</param>
    /// <param name="logger">The logger instance.</param>
    public AniDbProvider(
        HttpClient http,
        MetadataCache cache,
        AniDbConfiguration config,
        ILogger<AniDbProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _logger = logger;
        _liveConfiguration = liveConfiguration;

        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MediaMatch/1.0");
        _http.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(string query, CancellationToken ct = default)
        => await SearchAnimeAsync(query, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> SearchAnimeAsync(string title, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _logger.LogDebug(
            "AniDB title search is disabled because the HTTP API has no verified title-index endpoint; skipping {Title}",
            title);
        return Array.Empty<SearchResult>();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        SearchResult series, SortOrder sortOrder = SortOrder.Airdate, CancellationToken ct = default)
        => await GetAnimeEpisodesAsync(series.Id, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Episode>> GetAnimeEpisodesAsync(int animeId, CancellationToken ct = default)
    {
        var cacheKey = new MetadataCacheKey(
            "anidb",
            "anime-episodes",
            animeId.ToString(CultureInfo.InvariantCulture),
            "en",
            "1");
        return await _cache.GetOrCreateAsync<IReadOnlyList<Episode>>(cacheKey, async token =>
        {
            _logger.LogDebug("AniDB fetching episodes for anime {AnimeId}", animeId);

            var url = BuildApiUrl("anime", ("aid", animeId.ToString(CultureInfo.InvariantCulture)));
            var xml = await GetXmlAsync(url, token).ConfigureAwait(false);
            if (xml is null)
                return Array.Empty<Episode>();

            var seriesName = xml.Descendants("title")
                .FirstOrDefault(t => t.Attribute("type")?.Value == "main")
                ?.Value ?? $"Anime {animeId}";

            var episodes = new List<Episode>();
            var epElements = xml.Descendants("episode");

            foreach (var ep in epElements)
            {
                var epnoElement = ep.Element("epno");
                if (epnoElement is null) continue;

                var epnoType = epnoElement.Attribute("type")?.Value ?? "1";
                var epnoText = epnoElement.Value;

                int season;
                int episodeNumber;
                int? special = null;

                if (epnoType == "1" && int.TryParse(epnoText, out var normalEp))
                {
                    // Regular episode
                    season = 1;
                    episodeNumber = normalEp;
                }
                else if (epnoType == "2")
                {
                    // Special
                    season = 0;
                    int.TryParse(epnoText.TrimStart('S'), out var specNum);
                    episodeNumber = specNum;
                    special = specNum;
                }
                else
                {
                    continue; // Skip credits, trailers, etc.
                }

                var title = ep.Elements("title")
                    .FirstOrDefault(t => t.Attribute("{http://www.w3.org/XML/1998/namespace}lang")?.Value == "en")
                    ?.Value ?? ep.Element("title")?.Value ?? string.Empty;

                var airDateStr = ep.Element("airdate")?.Value;

                episodes.Add(new Episode(
                    SeriesName: seriesName,
                    Season: season,
                    EpisodeNumber: episodeNumber,
                    Title: title,
                    AbsoluteNumber: epnoType == "1" ? episodeNumber : null,
                    Special: special,
                    AirDate: SimpleDate.TryParse(airDateStr),
                    SeriesId: animeId.ToString(CultureInfo.InvariantCulture),
                    SortOrder: SortOrder.AbsoluteNumber));
            }

            return episodes.OrderBy(e => e.Season).ThenBy(e => e.EpisodeNumber).ToList().AsReadOnly();
        },
        MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<Episode>>(),
        ttl: TimeSpan.FromMinutes(
            _liveConfiguration?.Current.Api.CacheTtlMinutes ?? 60),
        ct: ct,
        isCacheable: static results => results.Count > 0).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SeriesInfo> GetSeriesInfoAsync(SearchResult series, CancellationToken ct = default)
        => await GetAnimeInfoAsync(series.Id, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<SeriesInfo> GetAnimeInfoAsync(int animeId, CancellationToken ct = default)
    {
        var cacheKey = new MetadataCacheKey(
            "anidb",
            "anime-info",
            animeId.ToString(CultureInfo.InvariantCulture),
            "en",
            "1");
        return await _cache.GetOrCreateAsync<SeriesInfo>(cacheKey, async token =>
        {
            _logger.LogDebug("AniDB series info: {AnimeId}", animeId);

            var url = BuildApiUrl("anime", ("aid", animeId.ToString(CultureInfo.InvariantCulture)));
            var xml = await GetXmlAsync(url, token).ConfigureAwait(false);
            if (xml is null)
                throw new InvalidOperationException($"AniDB returned no data for anime {animeId}");

            var mainTitle = xml.Descendants("title")
                .FirstOrDefault(t => t.Attribute("type")?.Value == "main")
                ?.Value ?? $"Anime {animeId}";

            var description = xml.Element("description")?.Value;

            var startDateStr = xml.Element("startdate")?.Value;
            var endDateStr = xml.Element("enddate")?.Value;

            var rating = xml.Element("ratings")?.Element("permanent")?.Value;
            double? ratingValue = rating is not null && double.TryParse(rating, CultureInfo.InvariantCulture, out var r) ? r : null;

            var genres = xml.Descendants("tag")
                .Select(t => t.Element("name")?.Value)
                .Where(n => n is not null)
                .Cast<string>()
                .Take(10)
                .ToList();

            var aliases = xml.Descendants("title")
                .Where(t => t.Attribute("type")?.Value is "official" or "synonym")
                .Select(t => t.Value)
                .ToList();

            var type = xml.Element("type")?.Value;

            return new SeriesInfo(
                Name: mainTitle,
                Id: animeId.ToString(CultureInfo.InvariantCulture),
                Overview: description,
                Network: null,
                Status: type,
                Rating: ratingValue,
                Runtime: null,
                Genres: genres,
                StartDate: SimpleDate.TryParse(startDateStr),
                AliasNames: aliases.Count > 0 ? aliases : null);
        },
        MetadataCacheJsonSerializerContext.GetTypeInfo<SeriesInfo>(),
        ttl: TimeSpan.FromMinutes(
            _liveConfiguration?.Current.Api.CacheTtlMinutes ?? 60),
        ct: ct,
        isCacheable: static info =>
            !string.IsNullOrWhiteSpace(info.Id) &&
            !string.IsNullOrWhiteSpace(info.Name)).ConfigureAwait(false);
    }

    // ── Rate-limited XML fetching ────────────────────────────────

    private async Task<XElement?> GetXmlAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.ClientName))
        {
            _logger.LogDebug("AniDB client name not configured, skipping request");
            return null;
        }

        var maximumAttempts = Math.Max(1, _config.MaxRetries + 1);
        var attempt = 0;

        while (attempt < maximumAttempts)
        {
            await EnforceRateLimitAsync(ct).ConfigureAwait(false);
            attempt++;
            try
            {
                using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);

                if ((int)response.StatusCode == 429)
                {
                    var retryAfter = GetRetryAfter(response, DateTimeOffset.UtcNow);
                    if (attempt >= maximumAttempts)
                    {
                        _logger.LogWarning(
                            "AniDB remained rate limited after {Attempts} attempts; stopping request",
                            maximumAttempts);
                        return null;
                    }

                    _logger.LogWarning("AniDB rate limited, backing off {Seconds}s", retryAfter.TotalSeconds);
                    await Task.Delay(retryAfter, ct).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();

                var content = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(content))
                    return null;

                var doc = SafeXmlParser.Parse(content);

                // AniDB returns <error> element on failures
                var errorElement = doc.Root?.Element("error");
                if (errorElement is not null)
                {
                    _logger.LogWarning("AniDB API error: {Error}", errorElement.Value);
                    return null;
                }

                return doc.Root;
            }
            catch (HttpRequestException ex) when (
                attempt < maximumAttempts && IsTransient(ex))
            {
                var delay = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt), 10));
                _logger.LogWarning(ex, "Transient failure on AniDB, retry {Attempt}/{Max} in {Delay}s",
                    attempt, maximumAttempts, delay.TotalSeconds);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (
                !ct.IsCancellationRequested && attempt < maximumAttempts)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt), 10));
                _logger.LogWarning(ex, "AniDB request timed out, retry {Attempt}/{Max} in {Delay}s",
                    attempt, maximumAttempts, delay.TotalSeconds);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "AniDB request timed out after {Attempts} attempts; stopping request",
                    maximumAttempts);
                return null;
            }
            catch (XmlException ex)
            {
                _logger.LogWarning(ex, "AniDB returned invalid XML");
                return null;
            }
        }

        return null;
    }

    private async Task EnforceRateLimitAsync(CancellationToken ct)
    {
        await _rateLimitGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - _lastRequestTime;
            var minInterval = TimeSpan.FromMilliseconds(_config.RateLimitIntervalMs);

            if (elapsed < minInterval)
            {
                var waitTime = minInterval - elapsed;
                _logger.LogDebug("AniDB rate limit: waiting {Ms}ms", waitTime.TotalMilliseconds);
                await Task.Delay(waitTime, ct).ConfigureAwait(false);
            }

            _lastRequestTime = DateTimeOffset.UtcNow;
        }
        finally
        {
            _rateLimitGate.Release();
        }
    }

    private string BuildApiUrl(string request, params (string key, string value)[] parameters)
    {
        var url = $"{_config.BaseUrl}?request={request}&client={Uri.EscapeDataString(_config.ClientName)}&clientver={_config.ClientVersion}&protover={_config.ProtocolVersion}";

        foreach (var (key, value) in parameters)
        {
            url += $"&{key}={Uri.EscapeDataString(value)}";
        }

        return url;
    }

    internal static TimeSpan GetRetryAfter(
        HttpResponseMessage response,
        DateTimeOffset now)
    {
        var retryAfter = response.Headers.RetryAfter;
        var value = retryAfter?.Delta
            ?? (retryAfter?.Date is { } retryDate
                ? retryDate - now
                : TimeSpan.FromSeconds(4));

        if (value <= TimeSpan.Zero)
            return TimeSpan.Zero;

        return value > MaximumRetryAfter ? MaximumRetryAfter : value;
    }

    private static bool IsTransient(HttpRequestException ex)
    {
        return ex.StatusCode is System.Net.HttpStatusCode.ServiceUnavailable
            or System.Net.HttpStatusCode.GatewayTimeout
            or System.Net.HttpStatusCode.RequestTimeout
            or null;
    }
}
