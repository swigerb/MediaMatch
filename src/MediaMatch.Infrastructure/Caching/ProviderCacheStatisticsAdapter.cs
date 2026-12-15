using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>Adapts persistent metadata-cache statistics to provider diagnostics.</summary>
public sealed class ProviderCacheStatisticsAdapter(MetadataCache cache)
    : IProviderCacheStatistics
{
    private readonly MetadataCache _cache = cache;

    /// <inheritdoc />
    public async Task<ProviderCacheStatistics> GetProviderStatisticsAsync(
        CancellationToken ct = default)
    {
        var statistics = await _cache.GetStatisticsAsync(ct).ConfigureAwait(false);
        return new ProviderCacheStatistics(
            statistics.ByProvider
                .ToDictionary(
                    pair => pair.Key,
                    pair => new ProviderCacheEntryStatistics(
                        pair.Value.EntryCount,
                        pair.Value.TotalBytes),
                    StringComparer.OrdinalIgnoreCase));
    }
}
