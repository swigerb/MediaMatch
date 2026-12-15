namespace MediaMatch.Core.Services;

/// <summary>Provides aggregate metadata-cache statistics grouped by provider.</summary>
public interface IProviderCacheStatistics
{
    Task<ProviderCacheStatistics> GetProviderStatisticsAsync(
        CancellationToken ct = default);
}

/// <summary>Metadata-cache entry counts and bytes, grouped by stable provider ID.</summary>
public sealed record ProviderCacheStatistics(
    IReadOnlyDictionary<string, ProviderCacheEntryStatistics> ByProvider);

/// <summary>Metadata-cache size for one provider.</summary>
public sealed record ProviderCacheEntryStatistics(
    long EntryCount,
    long TotalBytes);
