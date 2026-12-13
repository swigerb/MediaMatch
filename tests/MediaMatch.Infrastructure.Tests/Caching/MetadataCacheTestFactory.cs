using MediaMatch.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Memory;

namespace MediaMatch.Infrastructure.Tests.Caching;

internal static class MetadataCacheTestFactory
{
    public static MetadataCache Create(
        IMemoryCache? memoryCache = null,
        string? persistentCacheDirectory = null) =>
        new(
            memoryCache ?? new MemoryCache(new MemoryCacheOptions()),
            persistentCacheDirectory: persistentCacheDirectory ??
                Path.Combine(
                    Path.GetTempPath(),
                    "MediaMatch",
                    "InfrastructureTests",
                    Guid.NewGuid().ToString("N")));
}
