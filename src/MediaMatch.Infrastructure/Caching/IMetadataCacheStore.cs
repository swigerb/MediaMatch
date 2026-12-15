using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>Provides persistent storage for metadata cache entries.</summary>
public interface IMetadataCacheStore
{
    /// <summary>Validates that an in-memory persistent-cache entry is still usable.</summary>
    Task<bool> ValidateAsync(CancellationToken ct = default);

    /// <summary>Reads an entry or creates and persists it on a miss.</summary>
    Task<MetadataCacheStoreResult<T>> GetOrCreateAsync<T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        JsonTypeInfo<T> valueTypeInfo,
        TimeSpan ttl,
        Func<T, bool> isCacheable,
        Func<T, TimeSpan>? ttlSelector = null,
        CancellationToken ct = default);

    /// <summary>Clears all entries owned by the store.</summary>
    Task<bool> ClearAsync(CancellationToken ct = default);

    /// <summary>Gets storage statistics.</summary>
    Task<MetadataCacheStatistics> GetStatisticsAsync(CancellationToken ct = default);
}

/// <summary>The value and remaining lifetime returned by a persistent cache store.</summary>
public sealed record MetadataCacheStoreResult<T>(
    T Value,
    TimeSpan RemainingTtl,
    bool IsPersistent = false,
    bool WasPersistentHit = false);

/// <summary>Persistent metadata cache statistics.</summary>
public sealed record MetadataCacheStatistics(
    long EntryCount,
    long TotalBytes,
    DateTimeOffset? OldestEntryUtc,
    DateTimeOffset? NewestEntryUtc,
    string Store,
    IReadOnlyDictionary<string, MetadataCacheProviderStatistics>? ProviderStatistics = null)
{
    [JsonIgnore]
    public IReadOnlyDictionary<string, MetadataCacheProviderStatistics> ByProvider =>
        ProviderStatistics ?? EmptyProviderStatistics;

    private static readonly IReadOnlyDictionary<string, MetadataCacheProviderStatistics>
        EmptyProviderStatistics =
            new Dictionary<string, MetadataCacheProviderStatistics>(
                StringComparer.OrdinalIgnoreCase);
}

/// <summary>Persistent cache size for one metadata provider.</summary>
public sealed record MetadataCacheProviderStatistics(
    long EntryCount,
    long TotalBytes);
