using FluentAssertions;
using MediaMatch.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Memory;

namespace MediaMatch.Infrastructure.Tests.Caching;

public sealed class MetadataCacheTests : IDisposable
{
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly MetadataCache _sut;

    public MetadataCacheTests()
    {
        _sut = new MetadataCache(_memoryCache, defaultTtlMinutes: 5);
    }

    [Fact]
    public async Task GetOrCreateAsync_CacheMiss_CallsFactory()
    {
        var callCount = 0;

        var result = await _sut.GetOrCreateAsync("key1", () =>
        {
            callCount++;
            return Task.FromResult("value1");
        });

        result.Should().Be("value1");
        callCount.Should().Be(1);
    }

    [Fact]
    public async Task GetOrCreateAsync_CacheHit_SkipsFactory()
    {
        // Seed the cache via a first call
        await _sut.GetOrCreateAsync("key2", () => Task.FromResult("original"));

        var factoryCalled = false;
        var result = await _sut.GetOrCreateAsync("key2", () =>
        {
            factoryCalled = true;
            return Task.FromResult("should-not-be-used");
        });

        result.Should().Be("original");
        factoryCalled.Should().BeFalse();
    }

    [Fact]
    public async Task GetOrCreateAsync_CustomTtl_UsesProvidedTtl()
    {
        var shortTtl = TimeSpan.FromMilliseconds(50);

        await _sut.GetOrCreateAsync("ttl-key", () => Task.FromResult("v1"), ttl: shortTtl);

        // Wait for the TTL to expire
        await Task.Delay(100);

        var factoryCalled = false;
        var result = await _sut.GetOrCreateAsync("ttl-key", () =>
        {
            factoryCalled = true;
            return Task.FromResult("v2");
        }, ttl: shortTtl);

        factoryCalled.Should().BeTrue();
        result.Should().Be("v2");
    }

    [Fact]
    public async Task Remove_ExistingKey_ClearsCache()
    {
        await _sut.GetOrCreateAsync("rm-key", () => Task.FromResult("original"));

        _sut.Remove("rm-key");

        var factoryCalled = false;
        var result = await _sut.GetOrCreateAsync("rm-key", () =>
        {
            factoryCalled = true;
            return Task.FromResult("recreated");
        });

        factoryCalled.Should().BeTrue();
        result.Should().Be("recreated");
    }

    [Fact]
    public async Task GetOrCreateAsync_ConcurrentAccess_IsThreadSafe()
    {
        var callCount = 0;

        var tasks = Enumerable.Range(0, 20).Select(_ =>
            _sut.GetOrCreateAsync("concurrent-key", async () =>
            {
                Interlocked.Increment(ref callCount);
                await Task.Delay(10);
                return 42;
            }));

        var results = await Task.WhenAll(tasks);

        results.Should().AllBeEquivalentTo(42);
        // Factory may be called more than once due to race, but all results must be consistent
        callCount.Should().BeGreaterThanOrEqualTo(1);
    }

    public void Dispose() => _memoryCache.Dispose();
}

public sealed class PersistentMetadataCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "MediaMatch",
        nameof(PersistentMetadataCacheTests),
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task GetOrCreateAsync_SecondInstanceWithinTtl_ReusesPersistentValue()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("movie-search:matrix");

        await first.GetOrCreateAsync<IReadOnlyList<string>>(
            key,
            _ => Task.FromResult<IReadOnlyList<string>>(["original"]));

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var second = CreateCache(secondMemory);
        var factoryCalled = false;
        var result = await second.GetOrCreateAsync<IReadOnlyList<string>>(
            key,
            _ =>
            {
                factoryCalled = true;
                return Task.FromResult<IReadOnlyList<string>>(["replacement"]);
            });

        result.Should().Equal("original");
        factoryCalled.Should().BeFalse();
    }

    [Fact]
    public async Task GetOrCreateAsync_BypassTrue_SkipsReadsAndWrites()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("movie-info:42");

        await first.GetOrCreateAsync(key, _ => Task.FromResult("cached"));

        var bypassed = await first.GetOrCreateAsync(
            key,
            _ => Task.FromResult("fresh"),
            bypass: true);

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var second = CreateCache(secondMemory);
        var persisted = await second.GetOrCreateAsync(
            key,
            _ => Task.FromResult("replacement"));

        bypassed.Should().Be("fresh");
        persisted.Should().Be("cached");
    }

    [Fact]
    public async Task ClearAsync_RemovesMemoryAndPersistentEntries()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("episodes:series:42");
        await first.GetOrCreateAsync(key, _ => Task.FromResult("old"));

        await first.ClearAsync();

        var afterClearInFirst = await first.GetOrCreateAsync(
            key,
            _ => Task.FromResult("new-first"));
        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var afterClearInSecond = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ => Task.FromResult("new-second"));

        afterClearInFirst.Should().Be("new-first");
        afterClearInSecond.Should().Be("new-first");
    }

    [Theory]
    [InlineData("tmdb", "movie-search", "en-US", "1")]
    [InlineData("tvdb", "movie-search", "en-US", "1")]
    [InlineData("tmdb", "movie-search", "fr-FR", "1")]
    [InlineData("tmdb", "movie-search", "en-US", "2")]
    public async Task GetOrCreateAsync_NamespacePartDiffers_CreatesSeparateEntry(
        string provider,
        string operation,
        string language,
        string schemaVersion)
    {
        var originalKey = CreateKey("same-identity");
        var namespacedKey = new MetadataCacheKey(
            provider,
            operation,
            "same-identity",
            language,
            schemaVersion);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);

        await cache.GetOrCreateAsync(originalKey, _ => Task.FromResult("original"));
        var factoryCalled = false;
        var value = await cache.GetOrCreateAsync(
            namespacedKey,
            _ =>
            {
                factoryCalled = true;
                return Task.FromResult("separate");
            });

        if (namespacedKey == originalKey)
        {
            factoryCalled.Should().BeFalse();
            value.Should().Be("original");
        }
        else
        {
            factoryCalled.Should().BeTrue();
            value.Should().Be("separate");
        }
    }

    [Fact]
    public async Task GetOrCreateAsync_ExpiredPersistentEntry_InvokesFactory()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("movie-search:expired");
        await first.GetOrCreateAsync(
            key,
            _ => Task.FromResult("old"),
            ttl: TimeSpan.FromMilliseconds(40));
        await Task.Delay(80);

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var result = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ => Task.FromResult("fresh"),
            ttl: TimeSpan.FromMinutes(1));

        result.Should().Be("fresh");
    }

    [Fact]
    public async Task GetOrCreateAsync_CorruptPersistentEntry_TreatsAsMiss()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("movie-search:corrupt");
        await first.GetOrCreateAsync(key, _ => Task.FromResult("old"));
        var entryPath = Directory.GetFiles(_directory, "*.json").Single();
        await File.WriteAllTextAsync(entryPath, "{ definitely not json");

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var result = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ => Task.FromResult("fresh"));

        result.Should().Be("fresh");
    }

    [Fact]
    public async Task GetOrCreateAsync_ConcurrentInstances_InvokeFactoryOnce()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var second = CreateCache(secondMemory);
        var key = CreateKey("movie-search:concurrent");
        var callCount = 0;

        var tasks = Enumerable.Range(0, 20).Select(async i =>
        {
            var cache = i % 2 == 0 ? first : second;
            return await cache.GetOrCreateAsync(
                key,
                async _ =>
                {
                    Interlocked.Increment(ref callCount);
                    await Task.Delay(30);
                    return 42;
                });
        });

        var results = await Task.WhenAll(tasks);

        results.Should().AllBeEquivalentTo(42);
        callCount.Should().Be(1);
    }

    [Fact]
    public async Task GetOrCreateAsync_IdentityWithCredential_DoesNotExposeIdentityOnDisk()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var secret = "api_key=top-secret";
        var key = new MetadataCacheKey("tmdb", "search", secret, "en-US", "1");

        await cache.GetOrCreateAsync(key, _ => Task.FromResult("value"));

        var persisted = await File.ReadAllTextAsync(
            Directory.GetFiles(_directory, "*.json").Single());
        persisted.Should().NotContain(secret);
        Directory.GetFiles(_directory, "*.json").Single()
            .Should().NotContain("top-secret");
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private MetadataCache CreateCache(IMemoryCache memoryCache) =>
        new(memoryCache, defaultTtlMinutes: 5, persistentCacheDirectory: _directory);

    private static MetadataCacheKey CreateKey(string identity) =>
        new("tmdb", "movie-search", identity, "en-US", "1");
}
