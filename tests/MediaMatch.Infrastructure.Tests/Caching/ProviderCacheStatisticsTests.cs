using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace MediaMatch.Infrastructure.Tests.Caching;

public sealed class ProviderCacheStatisticsTests
{
    [Fact]
    public async Task FileStore_MultipleProviders_ReportsPerProviderEntriesAndBytes()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            using var memory = new MemoryCache(new MemoryCacheOptions());
            var cache = new MetadataCache(
                memory,
                persistentCacheDirectory: directory);
            await PopulateAsync(cache);

            var statistics = await new ProviderCacheStatisticsAdapter(cache)
                .GetProviderStatisticsAsync();

            statistics.ByProvider.Keys
                .Should().BeEquivalentTo("tmdb", "tvmaze");
            statistics.ByProvider["tmdb"].EntryCount.Should().Be(1);
            statistics.ByProvider["tvmaze"].EntryCount.Should().Be(2);
            statistics.ByProvider.Values.Sum(value => value.TotalBytes)
                .Should().BeGreaterThan(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteStore_MultipleProviders_ReportsPerProviderEntriesAndBytes()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            using var memory = new MemoryCache(new MemoryCacheOptions());
            using var store = new SqliteMetadataCacheStore(directory);
            var cache = new MetadataCache(memory, store: store);
            await PopulateAsync(cache);

            var statistics = await new ProviderCacheStatisticsAdapter(cache)
                .GetProviderStatisticsAsync();

            statistics.ByProvider.Keys
                .Should().BeEquivalentTo("tmdb", "tvmaze");
            statistics.ByProvider["tmdb"].EntryCount.Should().Be(1);
            statistics.ByProvider["tvmaze"].EntryCount.Should().Be(2);
            statistics.ByProvider.Values.Sum(value => value.TotalBytes)
                .Should().BeGreaterThan(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task PopulateAsync(MetadataCache cache)
    {
        var valueType = (JsonTypeInfo<string>)
            JsonSerializerOptions.Default.GetTypeInfo(typeof(string))!;
        await cache.GetOrCreateAsync(
            new MetadataCacheKey("tmdb", "movie-search", "one", "en", "1"),
            _ => Task.FromResult("tmdb"),
            valueType);
        await cache.GetOrCreateAsync(
            new MetadataCacheKey("tvmaze", "series-search", "one", "en", "1"),
            _ => Task.FromResult("tvmaze"),
            valueType);
        await cache.GetOrCreateAsync(
            new MetadataCacheKey("tvmaze", "series-search", "two", "en", "1"),
            _ => Task.FromResult("tvmaze"),
            valueType);
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"mediamatch-cache-stats-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
