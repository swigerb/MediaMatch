using System.Globalization;
using System.Xml.Linq;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Fallback provider that maps AniDB anime IDs to TVDb series IDs
/// using the community-maintained anime-lists mapping XML.
/// When AniDB direct lookup fails, falls back to TVDb via the mapping.
/// </summary>
public sealed class AniDbTvdbMappingProvider
{
    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly AniDbConfiguration _config;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly ILogger<AniDbTvdbMappingProvider> _logger;

    private Dictionary<int, int>? _anidbToTvdbMap;

    /// <summary>Initializes a new instance of the <see cref="AniDbTvdbMappingProvider"/> class.</summary>
    /// <param name="http">The bounded HTTP client used to download the mapping file.</param>
    /// <param name="cache">The metadata cache for storing API responses.</param>
    /// <param name="config">The AniDB-specific configuration.</param>
    /// <param name="episodeProviders">The registered episode providers, used for TVDb fallback.</param>
    /// <param name="logger">The logger instance.</param>
    public AniDbTvdbMappingProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        AniDbConfiguration config,
        IEnumerable<IEpisodeProvider> episodeProviders,
        ILogger<AniDbTvdbMappingProvider> logger)
    {
        _http = http;
        _cache = cache;
        _config = config;
        _episodeProviders = episodeProviders.ToList();
        _logger = logger;

    }

    /// <summary>
    /// Attempts to map an AniDB anime ID to a TVDb series ID.
    /// Returns null if no mapping is found.
    /// </summary>
    public async Task<int?> MapAniDbToTvdbAsync(int anidbId, CancellationToken ct = default)
    {
        var mapping = await GetMappingAsync(ct).ConfigureAwait(false);
        return mapping.TryGetValue(anidbId, out var tvdbId) ? tvdbId : null;
    }

    /// <summary>
    /// Attempts to map a TVDb series ID to an AniDB anime ID.
    /// Returns null if no mapping is found.
    /// </summary>
    public async Task<int?> MapTvdbToAniDbAsync(int tvdbId, CancellationToken ct = default)
    {
        var mapping = await GetMappingAsync(ct).ConfigureAwait(false);
        var entry = mapping.FirstOrDefault(kv => kv.Value == tvdbId);
        return entry.Key != 0 ? entry.Key : null;
    }

    /// <summary>
    /// Falls back to TVDb when AniDB direct lookup fails.
    /// Maps the AniDB ID to a TVDb ID and queries the TVDb provider.
    /// </summary>
    public async Task<IReadOnlyList<Episode>> GetEpisodesViaTvdbFallbackAsync(
        int anidbId, string seriesName, CancellationToken ct = default)
    {
        var tvdbId = await MapAniDbToTvdbAsync(anidbId, ct).ConfigureAwait(false);
        if (tvdbId is null)
        {
            _logger.LogDebug("No TVDb mapping found for AniDB anime {AniDbId}", anidbId);
            return Array.Empty<Episode>();
        }

        var tvdbProvider = ResolveTvdbProvider();
        if (tvdbProvider is null)
        {
            _logger.LogWarning("TVDb provider not available for fallback");
            return Array.Empty<Episode>();
        }

        _logger.LogInformation("Falling back to TVDb (ID={TvdbId}) for AniDB anime {AniDbId}", tvdbId, anidbId);

        var searchResult = new SearchResult(seriesName, tvdbId.Value);
        return await tvdbProvider.GetEpisodesAsync(searchResult, SortOrder.Airdate, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Falls back to TVDb for series info when AniDB direct lookup fails.
    /// </summary>
    public async Task<SeriesInfo?> GetSeriesInfoViaTvdbFallbackAsync(
        int anidbId, string seriesName, CancellationToken ct = default)
    {
        var tvdbId = await MapAniDbToTvdbAsync(anidbId, ct).ConfigureAwait(false);
        if (tvdbId is null)
            return null;

        var tvdbProvider = ResolveTvdbProvider();
        if (tvdbProvider is null)
            return null;

        var searchResult = new SearchResult(seriesName, tvdbId.Value);
        return await tvdbProvider.GetSeriesInfoAsync(searchResult, ct).ConfigureAwait(false);
    }

    internal IEpisodeProvider? ResolveTvdbProvider() =>
        _episodeProviders.FirstOrDefault(provider =>
            provider is IProviderIdentity identity &&
            identity.ProviderId.Equals("tvdb", StringComparison.OrdinalIgnoreCase));

    // ── Mapping file management ──────────────────────────────────

    private async Task<Dictionary<int, int>> GetMappingAsync(CancellationToken ct)
    {
        try
        {
            var key = new MetadataCacheKey(
                "anidb",
                "tvdb-mapping",
                _config.TvdbMappingUrl,
                "all",
                "1");
            var map = await _cache.GetOrCreateAsync<Dictionary<int, int>>(key, async token =>
            {
                _logger.LogInformation(
                    "Downloading AniDB-TVDb mapping file from {Url}",
                    _config.TvdbMappingUrl);

                var content = await _http
                    .GetStringAsync(_config.TvdbMappingUrl, token)
                    .ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(content))
                    return new Dictionary<int, int>();
                var doc = SafeXmlParser.Parse(content);
                var downloadedMap = new Dictionary<int, int>();

                foreach (var anime in doc.Descendants("anime"))
                {
                    var anidbIdStr = anime.Attribute("anidbid")?.Value;
                    var tvdbIdStr = anime.Attribute("tvdbid")?.Value;

                    if (anidbIdStr is not null && tvdbIdStr is not null
                        && int.TryParse(anidbIdStr, CultureInfo.InvariantCulture, out var anidbId)
                        && int.TryParse(tvdbIdStr, CultureInfo.InvariantCulture, out var tvdbId)
                        && tvdbId > 0)
                    {
                        downloadedMap[anidbId] = tvdbId;
                    }
                }

                return downloadedMap;
            },
            MetadataCacheJsonSerializerContext.GetTypeInfo<Dictionary<int, int>>(),
            ttl: TimeSpan.FromHours(_config.MappingCacheHours),
            ct: ct,
            isCacheable: static downloaded => downloaded.Count > 0).ConfigureAwait(false);

            _anidbToTvdbMap = map;
            _logger.LogInformation("Loaded {Count} AniDB-TVDb mappings", map.Count);
            return map;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to download AniDB-TVDb mapping file");
            return _anidbToTvdbMap ?? new Dictionary<int, int>();
        }
    }
}
