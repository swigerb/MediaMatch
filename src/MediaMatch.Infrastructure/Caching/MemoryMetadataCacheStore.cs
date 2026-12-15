using System.Text.Json.Serialization.Metadata;

namespace MediaMatch.Infrastructure.Caching;

internal sealed class MemoryMetadataCacheStore : IMetadataCacheStore
{
    public Task<bool> ValidateAsync(CancellationToken ct = default) =>
        Task.FromResult(false);

    public async Task<MetadataCacheStoreResult<T>> GetOrCreateAsync<T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        JsonTypeInfo<T> valueTypeInfo,
        TimeSpan ttl,
        Func<T, bool> isCacheable,
        Func<T, TimeSpan>? ttlSelector = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(valueTypeInfo);
        ArgumentNullException.ThrowIfNull(isCacheable);

        var value = await factory(ct).ConfigureAwait(false);
        return new MetadataCacheStoreResult<T>(
            value,
            isCacheable(value) ? ttlSelector?.Invoke(value) ?? ttl : ttl);
    }

    public Task<bool> ClearAsync(CancellationToken ct = default) =>
        Task.FromResult(true);

    public Task<MetadataCacheStatistics> GetStatisticsAsync(
        CancellationToken ct = default) =>
        Task.FromResult(new MetadataCacheStatistics(
            0,
            0,
            null,
            null,
            "memory"));
}
