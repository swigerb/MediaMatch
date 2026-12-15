using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using MediaMatch.Core.Observability;
using MediaMatch.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Memory;

namespace MediaMatch.Infrastructure.Tests.Observability;

[Collection(TelemetryTestCollection.Name)]
public sealed class TelemetryCachePrivacyRegressionTests
{
    [Fact]
    public async Task GetOrCreateAsync_MissMemoryHitAndPersistentHit_RecordsExpectedCacheHitTags()
    {
        var stopped = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MediaMatchTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData,
            ActivityStopped = stopped.Add
        };
        ActivitySource.AddActivityListener(listener);

        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"MediaMatch-CachePrivacy-{Guid.NewGuid():N}");
        try
        {
            using var firstMemory = new MemoryCache(new MemoryCacheOptions());
            var first = new MetadataCache(
                firstMemory,
                persistentCacheDirectory: tempDirectory);
            var key = new MetadataCacheKey(
                "tmdb",
                "movie-search",
                "cache-marker-key",
                "en",
                "1");
            var type = (JsonTypeInfo<string>)
                JsonSerializerOptions.Default.GetTypeInfo(typeof(string))!;

            await first.GetOrCreateAsync(
                key,
                _ => Task.FromResult("first"),
                type);

            await first.GetOrCreateAsync(
                key,
                _ => Task.FromResult("replacement"),
                type);

            using var secondMemory = new MemoryCache(new MemoryCacheOptions());
            var second = new MetadataCache(
                secondMemory,
                persistentCacheDirectory: tempDirectory);
            await second.GetOrCreateAsync(
                key,
                _ => Task.FromResult("replacement"),
                type);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }

        var cacheActivities = stopped
            .Where(activity => activity.OperationName == MediaMatchTelemetry.CacheLookup)
            .ToArray();

        cacheActivities.Should().HaveCount(3);
        cacheActivities
            .Select(activity => activity.TagObjects
                .Single(tag => tag.Key == "cache.hit")
                .Value)
            .Cast<bool>()
            .Should().BeEquivalentTo(new[] { false, true, true });
    }
}
