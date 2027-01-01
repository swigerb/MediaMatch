using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Episode/series provider backed by the AniDB HTTP API.
/// Enforces AniDB's strict rate limit of ≤1 request per 2 seconds.
/// Uses XML parsing since AniDB returns XML responses.
/// </summary>
public sealed class AniDbProvider :
    IAniDbProvider,
    IProviderIdentity,
    IConfiguredMetadataProvider,
    IExactIdMetadataProvider
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly AniDbConfiguration _config;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<AniDbProvider> _logger;

    private readonly SemaphoreSlim _rateLimitGate = new(1, 1);
    private DateTimeOffset _lastRequestTime = DateTimeOffset.MinValue;
    private readonly TimeProvider _timeProvider;

    /// <inheritdoc />
    public string Name => "AniDB";

    /// <inheritdoc />
    public string ProviderId => "anidb";

    /// <inheritdoc />
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_config.ClientName);

    /// <summary>Initializes a new instance of the <see cref="AniDbProvider"/> class.</summary>
    /// <param name="http">The bounded HTTP client used for AniDB API requests.</param>
    /// <param name="cache">The metadata cache for storing API responses.</param>
    /// <param name="config">The AniDB-specific configuration.</param>
    /// <param name="logger">The logger instance.</param>
    public AniDbProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        AniDbConfiguration config,
        ILogger<AniDbProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null,
        TimeProvider? timeProvider = null)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _logger = logger;
        _liveConfiguration = liveConfiguration;
        _timeProvider = timeProvider ?? TimeProvider.System;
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
            "2");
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
                    SortOrder: SortOrder.AbsoluteNumber,
                    Runtime: ParseCount(ep.Element("length")?.Value),
                    Rating: ParseRating(ep.Element("rating")?.Value),
                    Overview: ep.Element("summary")?.Value,
                    ProviderId: ep.Attribute("id")?.Value));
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
            "2");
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

            var start = SimpleDate.TryParse(xml.Element("startdate")?.Value);
            var end = SimpleDate.TryParse(xml.Element("enddate")?.Value);
            var rating = xml.Element("ratings")?.Element("permanent");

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
                Rating: ParseRating(rating?.Value),
                Runtime: null,
                Genres: genres,
                StartDate: start,
                AliasNames: aliases.Count > 0 ? aliases : null,
                EpisodeCount: ParseCount(xml.Element("episodecount")?.Value),
                YearRange: SeriesInfo.FormatYearRange(start, end),
                MediaType: type,
                Votes: ParseCount(rating?.Attribute("count")?.Value));
        },
        MetadataCacheJsonSerializerContext.GetTypeInfo<SeriesInfo>(),
        ttl: TimeSpan.FromMinutes(
            _liveConfiguration?.Current.Api.CacheTtlMinutes ?? 60),
        ct: ct,
        isCacheable: static info =>
            !string.IsNullOrWhiteSpace(info.Id) &&
            !string.IsNullOrWhiteSpace(info.Name)).ConfigureAwait(false);
    }

    private static int? ParseCount(string? value) =>
        int.TryParse(value, CultureInfo.InvariantCulture, out var count) && count > 0 ? count : null;

    private static double? ParseRating(string? value) =>
        double.TryParse(value, CultureInfo.InvariantCulture, out var rating) && double.IsFinite(rating) ? rating : null;

    // ── Rate-limited XML fetching ────────────────────────────────

    private async Task<XElement?> GetXmlAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.ClientName))
        {
            _logger.LogDebug("AniDB client name not configured, skipping request");
            return null;
        }

        try
        {
            var content = await _http
                .GetStringAsync(url, EnforceRateLimitAsync, ct)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(content))
                return null;

            var doc = SafeXmlParser.Parse(content);
            var errorElement = doc.Root?.Element("error");
            if (errorElement is not null)
            {
                _logger.LogWarning("AniDB API error: {Error}", errorElement.Value);
                return null;
            }

            return doc.Root;
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            _logger.LogWarning(
                ex,
                "AniDB remained rate limited after the configured retry budget; stopping request");
            return null;
        }
        catch (Exception ex) when (
            ex is OperationCanceledException or HttpRequestException { InnerException: TimeoutException } &&
            !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "AniDB request timed out within its configured operation budget");
            return null;
        }
        catch (XmlException ex)
        {
            _logger.LogWarning(ex, "AniDB returned invalid XML");
            return null;
        }
    }

    private async Task EnforceRateLimitAsync(CancellationToken ct)
    {
        await _rateLimitGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            var elapsed = now - _lastRequestTime;
            var minInterval = TimeSpan.FromMilliseconds(_config.RateLimitIntervalMs);

            if (elapsed < minInterval)
            {
                var waitTime = minInterval - elapsed;
                _logger.LogDebug("AniDB rate limit: waiting {Ms}ms", waitTime.TotalMilliseconds);
                await Task.Delay(waitTime, _timeProvider, ct).ConfigureAwait(false);
            }

            _lastRequestTime = _timeProvider.GetUtcNow();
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

}
