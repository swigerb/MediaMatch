using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using FluentAssertions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace MediaMatch.Infrastructure.Tests.Caching;

public sealed class MetadataCacheTests : IDisposable
{
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly MetadataCache _sut;

    public MetadataCacheTests()
    {
        _sut = new MetadataCache(
            _memoryCache,
            defaultTtlMinutes: 5,
            persistentCacheDirectory: Path.Combine(Path.GetTempPath(), "MediaMatch", Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void Constructor_WithoutPersistentDirectory_UsesMemoryOnlyStore()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());

        var cache = new MetadataCache(memory);

        cache.Store.Should().BeOfType<MemoryMetadataCacheStore>();
    }

    [Fact]
    public void PersistentStoreConstructors_RequireExplicitDirectories()
    {
        GetPersistentDirectoryParameter(typeof(FileMetadataCacheStore))
            .HasDefaultValue.Should().BeFalse();
        GetPersistentDirectoryParameter(typeof(SqliteMetadataCacheStore))
            .HasDefaultValue.Should().BeFalse();
    }

    [Fact]
    public async Task GetOrCreateAsync_NestedSameStripeLookup_ThrowsWithoutDeadlocking()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateSingleStripeCache(memory);

        var action = async () => await cache
            .GetOrCreateAsync(
                "outer",
                () => cache.GetOrCreateAsync(
                    "inner",
                    () => Task.FromResult("inner")))
            .WaitAsync(TimeSpan.FromSeconds(2));

        await action.Should()
            .ThrowAsync<InvalidOperationException>()
            .WithMessage("*cannot be re-entered*");
    }

    [Fact]
    public async Task GetOrCreateAsync_CompletedLookup_ReleasesHeldStripe()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateSingleStripeCache(memory);

        await cache.GetOrCreateAsync(
            "first",
            () => Task.FromResult("first-value"));
        var second = await cache.GetOrCreateAsync(
            "second",
            () => Task.FromResult("second-value"));

        second.Should().Be("second-value");
    }

    [Fact]
    public void EntryLockLease_Dispose_RestoresPreviousHeldStripes()
    {
        using var entryLock = new SemaphoreSlim(1, 1);
        entryLock.Wait();
        var held = new AsyncLocal<int[]?>
        {
            Value = [2]
        };
        var leaseType = typeof(MetadataCache)
            .GetNestedType("EntryLockLease", BindingFlags.NonPublic)!;
        var lease = (IDisposable)Activator.CreateInstance(
            leaseType,
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic,
            binder: null,
            args:
            [
                entryLock,
                held,
                new[] { 2 },
                4
            ],
            culture: null)!;
        leaseType
            .GetMethod("Hold", BindingFlags.Instance | BindingFlags.Public)!
            .Invoke(lease, null);

        held.Value.Should().Equal(2, 4);
        lease.Dispose();

        held.Value.Should().Equal(2);
    }

    [Fact]
    public async Task GetOrCreateAsync_NestedDifferentStripeLookup_ThrowsWithoutDeadlocking()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(
            memory,
            60,
            persistentCacheDirectory: null,
            logger: null,
            timeProvider: null,
            store: null,
            entryLockCount: 2);
        const string outer = "outer";
        var outerStripe = (uint)StringComparer.Ordinal.GetHashCode(outer) % 2;
        var inner = Enumerable.Range(0, 100)
            .Select(index => $"inner-{index}")
            .First(key => (uint)StringComparer.Ordinal.GetHashCode(key) % 2 != outerStripe);

        var action = async () => await cache
            .GetOrCreateAsync(
                outer,
                () => cache.GetOrCreateAsync(
                    inner,
                    () => Task.FromResult("inner")))
            .WaitAsync(TimeSpan.FromSeconds(2));

        await action.Should()
            .ThrowAsync<InvalidOperationException>()
            .WithMessage("*while another entry lock is held*");
    }

    [Fact]
    public async Task GetOrCreateAsync_IndependentFlowsOnSameStripe_Serialize()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateSingleStripeCache(memory);
        var firstEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = false;

        var first = Task.Run(() => cache.GetOrCreateAsync(
            "first-flow",
            async () =>
            {
                firstEntered.SetResult();
                await releaseFirst.Task;
                return 1;
            }));
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = Task.Run(() => cache.GetOrCreateAsync(
            "second-flow",
            () =>
            {
                secondEntered = true;
                return Task.FromResult(2);
            }));
        await Task.Delay(50);

        secondEntered.Should().BeFalse();
        releaseFirst.SetResult();
        (await Task.WhenAll(first, second)).Should().Equal(1, 2);
        secondEntered.Should().BeTrue();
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
    public async Task MemoryStore_CacheableValue_UsesTtlSelector()
    {
        var requestedTtl = TimeSpan.FromMinutes(30);
        var store = new MemoryMetadataCacheStore();
        var typeInfo = (JsonTypeInfo<string>)JsonSerializerOptions.Default
            .GetTypeInfo(typeof(string));

        var result = await store.GetOrCreateAsync(
            new MetadataCacheKey("fixture", "search", "id", "en", "1"),
            _ => Task.FromResult("value"),
            typeInfo,
            TimeSpan.FromMinutes(5),
            static value => !string.IsNullOrEmpty(value),
            _ => requestedTtl);

        result.RemainingTtl.Should().Be(requestedTtl);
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

    private static System.Reflection.ParameterInfo GetPersistentDirectoryParameter(
        Type storeType) =>
        storeType
            .GetConstructors()
            .Single()
            .GetParameters()
            .Single(parameter => parameter.Name == "persistentCacheDirectory");

    private static MetadataCache CreateSingleStripeCache(IMemoryCache memory) =>
        new(
            memory,
            60,
            Path.Combine(
                Path.GetTempPath(),
                "MediaMatch",
                nameof(MetadataCacheTests),
                Guid.NewGuid().ToString("N")),
            null,
            null,
            null,
            entryLockCount: 1);
}

public sealed class PersistentMetadataCacheTests : IDisposable
{
    private const string _childCacheDirectoryVariable = "MEDIAMATCH_CACHE_TEST_DIRECTORY";
    private const string _childMarkerVariable = "MEDIAMATCH_CACHE_TEST_CHILD";
    private readonly string _directory =
        Environment.GetEnvironmentVariable(_childCacheDirectoryVariable) ??
        Path.Combine(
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
    public async Task GetOrCreateAsync_SecondProcessWithinTtl_ReusesPersistentValue()
    {
        if (Environment.GetEnvironmentVariable(_childMarkerVariable) == "1")
        {
            using var childMemory = new MemoryCache(new MemoryCacheOptions());
            var childResult = await CreateCache(childMemory).GetOrCreateAsync<string>(
                CreateKey("cross-process"),
                _ => throw new InvalidOperationException("Factory must not run in the offline child."));

            childResult.Should().Be("persisted-offline");
            return;
        }

        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        await CreateCache(firstMemory).GetOrCreateAsync(
            CreateKey("cross-process"),
            _ => Task.FromResult("persisted-offline"));

        var projectPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "MediaMatch.Infrastructure.Tests.csproj"));
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("test");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("--no-restore");
        startInfo.ArgumentList.Add("--configuration");
        startInfo.ArgumentList.Add(configuration);
        startInfo.ArgumentList.Add("--filter");
        startInfo.ArgumentList.Add(
            $"FullyQualifiedName={GetType().FullName}.{nameof(GetOrCreateAsync_SecondProcessWithinTtl_ReusesPersistentValue)}");
        startInfo.ArgumentList.Add("--logger");
        startInfo.ArgumentList.Add("console;verbosity=minimal");
        startInfo.Environment[_childCacheDirectoryVariable] = _directory;
        startInfo.Environment[_childMarkerVariable] = "1";

        using var child = Process.Start(startInfo);
        child.Should().NotBeNull();
        var output = child!.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await child.WaitForExitAsync(timeout.Token);
        var diagnostics = $"{await output}{await errors}";

        child.ExitCode.Should().Be(0, diagnostics);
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
    public async Task BypassScope_ConcurrentAndNestedOperations_RestoresPolicyWithoutChangingCachedValue()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var key = CreateKey("operation-scope");
        await cache.GetOrCreateAsync(key, _ => Task.FromResult("cached"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var bypassedOperation = Task.Run(async () =>
        {
            using (cache.BeginBypassScope())
            {
                entered.SetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                using (cache.BeginBypassScope())
                {
                    (await cache.GetOrCreateAsync(key, _ => Task.FromResult("nested"))).Should().Be("nested");
                }
                (await cache.GetOrCreateAsync(key, _ => Task.FromResult("outer"))).Should().Be("outer");
            }
            return await cache.GetOrCreateAsync<string>(
                key, _ => throw new InvalidOperationException("Scope should restore the cached value."));
        });

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            (await cache.GetOrCreateAsync<string>(
                key, _ => throw new InvalidOperationException("Other operations must still use cache.")))
                .Should().Be("cached");
        }
        finally
        {
            release.TrySetResult();
        }
        (await bypassedOperation).Should().Be("cached");
        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        (await CreateCache(secondMemory).GetOrCreateAsync<string>(
            key, _ => throw new InvalidOperationException("Bypass must not replace persistent data.")))
            .Should().Be("cached");
    }

    [Fact]
    public async Task BypassScope_FactoryThrows_RestoresLegacyCachePolicy()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        await cache.GetOrCreateAsync("legacy-scope", () => Task.FromResult("cached"));
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            using var scope = cache.BeginBypassScope();
            await cache.GetOrCreateAsync<string>("legacy-scope", () => throw new IOException("fixture failure"));
        });
        (await cache.GetOrCreateAsync("legacy-scope", () => Task.FromResult("incorrect"))).Should().Be("cached");
    }

    [Fact]
    public async Task ClearAsync_RemovesMemoryAndPersistentEntries()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("episodes:series:42");
        await first.GetOrCreateAsync(key, _ => Task.FromResult("old"));

        (await first.ClearAsync()).Should().BeTrue();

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

    [Fact]
    public async Task ClearAsync_HeldGenerationLock_DurablyBypassesOtherInstancesUntilRetrySucceeds()
    {
        var time = new TimerAdvancingFakeTimeProvider();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory, time);
        var key = CreateKey("clear-held-generation");
        await cache.GetOrCreateAsync(key, _ => Task.FromResult("old"));

        await using (var heldLock = new FileStream(
            Path.Combine(GetOwnedDirectory(), "generation.lock"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var clear = cache.ClearAsync();
            await time.AdvanceUntilCompletedAsync(clear);

            (await clear.WaitAsync(TimeSpan.FromSeconds(1))).Should().BeFalse();
            var callCount = 0;
            (await cache.GetOrCreateAsync(
                key,
                _ =>
                {
                    callCount++;
                    return Task.FromResult("fresh-after-failed-clear");
                })).Should().Be("fresh-after-failed-clear");
            callCount.Should().Be(1);

            using var otherMemory = new MemoryCache(new MemoryCacheOptions());
            var otherCalls = 0;
            var value = await CreateCache(otherMemory, time).GetOrCreateAsync(
                key,
                _ =>
                {
                    otherCalls++;
                    return Task.FromResult("fresh-in-other-instance");
                });
            value.Should().Be("fresh-in-other-instance");
            otherCalls.Should().Be(1);
            File.Exists(Path.Combine(GetOwnedDirectory(), "purge.pending")).Should().BeTrue();
        }

        (await cache.ClearAsync()).Should().BeTrue();
        File.Exists(Path.Combine(GetOwnedDirectory(), "purge.pending")).Should().BeFalse();
        using var freshMemory = new MemoryCache(new MemoryCacheOptions());
        var recoveryCalls = 0;
        (await CreateCache(freshMemory, time).GetOrCreateAsync(
            key,
            _ =>
            {
                recoveryCalls++;
                return Task.FromResult("fresh-after-recovery");
            })).Should().Be("fresh-after-recovery");
        recoveryCalls.Should().Be(1);
    }

    private sealed class TimerAdvancingFakeTimeProvider : FakeTimeProvider
    {
        private readonly Channel<TimeSpan> _timerRegistrations =
            Channel.CreateUnbounded<TimeSpan>();

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _timerRegistrations.Writer.TryWrite(dueTime);
            return timer;
        }

        public async Task AdvanceUntilCompletedAsync(Task operation)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!operation.IsCompleted)
            {
                var timerRegistration = _timerRegistrations.Reader
                    .ReadAsync(timeout.Token)
                    .AsTask();
                await Task.WhenAny(operation, timerRegistration);
                if (operation.IsCompleted)
                    return;

                Advance(await timerRegistration);
            }
        }
    }

    [Fact]
    public async Task GetOrCreateAsync_UnreadablePurgeMarker_BypassesPersistentReads()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("unreadable-purge-marker");
        await first.GetOrCreateAsync(key, _ => Task.FromResult("stale"));
        var markerPath = Path.Combine(GetOwnedDirectory(), "purge.pending");

        await using var heldMarker = new FileStream(
            markerPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);
        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var factoryCalls = 0;
        var result = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ =>
            {
                factoryCalls++;
                return Task.FromResult("fresh");
            });

        result.Should().Be("fresh");
        factoryCalls.Should().Be(1);
    }

    [Fact]
    public async Task ClearAsync_CancelledWhileGenerationLockHeld_LeavesPurgePending()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var key = CreateKey("cancelled-clear");
        await cache.GetOrCreateAsync(key, _ => Task.FromResult("stale"));
        var markerPath = Path.Combine(GetOwnedDirectory(), "purge.pending");
        await using (var heldLock = new FileStream(
            Path.Combine(GetOwnedDirectory(), "generation.lock"),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            using var cancellation = new CancellationTokenSource();
            var clear = cache.ClearAsync(cancellation.Token);
            for (var attempt = 0;
                 attempt < 100 && !File.Exists(markerPath);
                 attempt++)
            {
                await Task.Delay(1);
            }

            File.Exists(markerPath).Should().BeTrue();
            cancellation.Cancel();
            await FluentActions.Awaiting(() => clear)
                .Should().ThrowAsync<OperationCanceledException>();

            using var secondMemory = new MemoryCache(new MemoryCacheOptions());
            var factoryCalls = 0;
            (await CreateCache(secondMemory).GetOrCreateAsync(
                key,
                _ =>
                {
                    factoryCalls++;
                    return Task.FromResult("fresh");
                })).Should().Be("fresh");
            factoryCalls.Should().Be(1);
        }

        (await cache.ClearAsync()).Should().BeTrue();
        File.Exists(markerPath).Should().BeFalse();
    }

    [Fact]
    public async Task ClearAsync_InvalidGeneration_ReportsFailureWithoutRemovingData()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        await cache.GetOrCreateAsync(CreateKey("invalid-clear-generation"), _ => Task.FromResult("old"));
        var entryPath = GetSingleEntryPath();
        var entry = await File.ReadAllTextAsync(entryPath);
        await File.WriteAllTextAsync(Path.Combine(GetOwnedDirectory(), "generation.txt"), "invalid");

        (await cache.ClearAsync()).Should().BeFalse();

        (await File.ReadAllTextAsync(entryPath)).Should().Be(entry);
    }

    [Fact]
    public async Task ClearAsync_PersistentRootIsFile_ReportsFailureWithoutDeletingIt()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_directory)!);
        await File.WriteAllTextAsync(_directory, "not a cache directory");
        using var memory = new MemoryCache(new MemoryCacheOptions());

        (await CreateCache(memory).ClearAsync()).Should().BeFalse();

        (await File.ReadAllTextAsync(_directory)).Should().Be("not a cache directory");
    }

    [Fact]
    public async Task ClearAsync_EntryCannotBeDeleted_ReportsIncompletePurge()
    {
        if (!OperatingSystem.IsWindows()) { return; }
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        await cache.GetOrCreateAsync(CreateKey("held-clear-entry"), _ => Task.FromResult("old"));
        var entryPath = GetSingleEntryPath();
        await using (var heldEntry = new FileStream(
            entryPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            (await cache.ClearAsync()).Should().BeFalse();
            File.Exists(entryPath).Should().BeTrue();
        }

        (await cache.ClearAsync()).Should().BeTrue();
        File.Exists(entryPath).Should().BeFalse();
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
        var time = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory, time);
        var key = CreateKey("movie-search:expired");
        await first.GetOrCreateAsync(
            key,
            _ => Task.FromResult("old"),
            ttl: TimeSpan.FromMinutes(1));
        time.Advance(TimeSpan.FromMinutes(2));

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var result = await CreateCache(secondMemory, time).GetOrCreateAsync(
            key,
            _ => Task.FromResult("fresh"),
            ttl: TimeSpan.FromMinutes(5));

        result.Should().Be("fresh");
    }

    [Fact]
    public async Task GetOrCreateAsync_CorruptPersistentEntry_TreatsAsMiss()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        var key = CreateKey("movie-search:corrupt");
        await first.GetOrCreateAsync(key, _ => Task.FromResult("old"));
        var entryPath = GetSingleEntryPath();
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
    public async Task GetOrCreateAsync_HeldFileLock_DefaultToken_CompletesWithinBudgetWithoutWriting()
    {
        var time = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory, time);
        var key = CreateKey("held-lock");
        await first.GetOrCreateAsync(key, _ => Task.FromResult("persisted-before-lock"));
        var entryPath = GetSingleEntryPath();
        var persistedBefore = await File.ReadAllTextAsync(entryPath);

        await using var heldLock = new FileStream(
            $"{entryPath}.lock",
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);
        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var second = CreateCache(secondMemory, time);
        var start = time.GetUtcNow();
        var lookup = second.GetOrCreateAsync(key, _ => Task.FromResult("fresh-after-timeout"));

        for (var attempt = 0; attempt < 220 && !lookup.IsCompleted; attempt++)
        {
            time.Advance(TimeSpan.FromMilliseconds(10));
            await Task.Yield();
        }

        var result = await lookup.WaitAsync(TimeSpan.FromSeconds(1));

        result.Should().Be("fresh-after-timeout");
        (time.GetUtcNow() - start).Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(2.2));
        (await File.ReadAllTextAsync(entryPath)).Should().Be(persistedBefore);
    }

    [Fact]
    public async Task GetOrCreateAsync_HeldFileLock_CallerCancellation_Propagates()
    {
        var time = new FakeTimeProvider();
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory, time);
        var key = CreateKey("held-lock-cancellation");
        await first.GetOrCreateAsync(key, _ => Task.FromResult("persisted"));
        await using var heldLock = new FileStream(
            $"{GetSingleEntryPath()}.lock",
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);
        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var second = CreateCache(secondMemory, time);
        using var cancellation = new CancellationTokenSource();

        var lookup = second.GetOrCreateAsync(
            key,
            _ => Task.FromResult("unreachable"),
            ct: cancellation.Token);
        cancellation.Cancel();

        await FluentActions.Awaiting(() => lookup)
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetOrCreateAsync_PersistentRootIsFile_FallsBackToFactoryAndMemory()
    {
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(_directory)!).FullName;
        parent.Should().NotBeNull();
        await File.WriteAllTextAsync(_directory, "not a directory");
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var callCount = 0;

        var first = await cache.GetOrCreateAsync(CreateKey("root-is-file"), _ =>
        {
            callCount++;
            return Task.FromResult("fresh");
        });
        var second = await cache.GetOrCreateAsync(CreateKey("root-is-file"), _ =>
        {
            callCount++;
            return Task.FromResult("replacement");
        });

        first.Should().Be("fresh");
        second.Should().Be("fresh");
        callCount.Should().Be(1);
    }

    [Fact]
    public async Task GetOrCreateAsync_UnreadableGeneration_BypassesPreexistingMemory()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var key = CreateKey("unreadable-generation");
        await cache.GetOrCreateAsync(key, _ => Task.FromResult("pre-clear"));
        await File.WriteAllTextAsync(
            Path.Combine(GetOwnedDirectory(), "generation.txt"),
            "not-a-generation");

        var callCount = 0;
        var result = await cache.GetOrCreateAsync(key, _ =>
        {
            callCount++;
            return Task.FromResult("fresh");
        });

        result.Should().Be("fresh");
        callCount.Should().Be(1);
    }

    [Fact]
    public async Task GetOrCreateAsync_EmptyCollection_IsNotStoredOrReusedAcrossInstances()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var key = CreateKey("empty-list");
        var first = await CreateCache(firstMemory).GetOrCreateAsync(
            key,
            _ => Task.FromResult<IReadOnlyList<string>>([]));

        Directory.Exists(GetOwnedDirectory()).Should().BeTrue();
        Directory.GetFiles(GetOwnedDirectory(), "*.json").Should().BeEmpty();
        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var callCount = 0;
        var second = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ =>
            {
                callCount++;
                return Task.FromResult<IReadOnlyList<string>>(["real"]);
            });

        first.Should().BeEmpty();
        second.Should().Equal("real");
        callCount.Should().Be(1);
    }

    [Fact]
    public async Task GetOrCreateAsync_NullResult_IsNotPersisted()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var result = await CreateCache(memory).GetOrCreateAsync(
            CreateKey("null-result"),
            _ => Task.FromResult<string?>(null));

        result.Should().BeNull();
        Directory.GetFiles(GetOwnedDirectory(), "*.json").Should().BeEmpty();
    }

    [Fact]
    public async Task GetOrCreateAsync_WrapperProducerPredicate_PreventsFailedResultPersistence()
    {
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var key = CreateKey("wrapper-result");
        static bool IsCacheable(ProviderEnvelope value) => value.Results.Count > 0;
        await CreateCache(firstMemory).GetOrCreateAsync(
            key,
            _ => Task.FromResult(new ProviderEnvelope([])),
            isCacheable: IsCacheable);

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var callCount = 0;
        var result = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ =>
            {
                callCount++;
                return Task.FromResult(new ProviderEnvelope(["real"]));
            },
            isCacheable: IsCacheable);

        result.Results.Should().Equal("real");
        callCount.Should().Be(1);
        Directory.GetFiles(GetOwnedDirectory(), "*.json").Should().HaveCount(1);
    }

    [Fact]
    public async Task GetOrCreateAsync_FactoryException_PropagatesWithoutPersistence()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var action = () => cache.GetOrCreateAsync(
            CreateKey("factory-exception"),
            _ => Task.FromException<string>(new InvalidOperationException("provider failed")));

        await action.Should().ThrowAsync<InvalidOperationException>("provider failed");
        Directory.GetFiles(GetOwnedDirectory(), "*.json").Should().BeEmpty();
    }

    [Fact]
    public async Task ClearAsync_ForeignFilesSurviveAtRootAndOwnedDirectory()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        await cache.GetOrCreateAsync(
            CreateKey("clear-owned-only"),
            _ => Task.FromResult("cached"));
        var rootForeign = Path.Combine(_directory, "user-notes.json");
        var ownedForeign = Path.Combine(GetOwnedDirectory(), "user-notes.json");
        await File.WriteAllTextAsync(rootForeign, "root");
        await File.WriteAllTextAsync(ownedForeign, "owned");

        await cache.ClearAsync();

        File.Exists(rootForeign).Should().BeTrue();
        File.Exists(ownedForeign).Should().BeTrue();
        Directory.GetFiles(GetOwnedDirectory(), "*.json")
            .Should().ContainSingle()
            .Which.Should().Be(ownedForeign);
    }

    [Fact]
    public async Task ClearAsync_RacingFactory_DoesNotRestoreClearedEntry()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var key = CreateKey("clear-race");
        var factoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup = cache.GetOrCreateAsync(key, async _ =>
        {
            factoryStarted.SetResult();
            await releaseFactory.Task;
            return "pre-clear-result";
        });
        await factoryStarted.Task;

        await cache.ClearAsync();
        releaseFactory.SetResult();
        (await lookup).Should().Be("pre-clear-result");

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var factoryCalled = false;
        var result = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ =>
            {
                factoryCalled = true;
                return Task.FromResult("post-clear-result");
            });

        result.Should().Be("post-clear-result");
        factoryCalled.Should().BeTrue();
    }

    [Fact]
    public async Task GetOrCreateAsync_IdentityWithCredential_DoesNotExposeIdentityOnDisk()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var secret = "api_key=top-secret";
        var key = new MetadataCacheKey("tmdb", "search", secret, "en-US", "1");

        await cache.GetOrCreateAsync(key, _ => Task.FromResult("value"));

        var entryPath = GetSingleEntryPath();
        var persisted = await File.ReadAllTextAsync(entryPath);
        persisted.Should().NotContain(secret);
        entryPath.Should().NotContain("top-secret");
    }

    [Fact]
    public void SerializeIdentity_SupportedValues_MatchesJsonSerializerOutput()
    {
        object?[] values = ["Series & name", 42, null, SortOrder.DvdOrder];

        var identity = MetadataCacheKey.SerializeIdentity(values);

        identity.Should().Be(JsonSerializer.Serialize(values));
    }

    [Fact]
    public async Task GetOrCreateAsync_SourceGeneratedTypeInfo_RoundTripsPersistentValue()
    {
        var key = CreateKey("source-generated");
        var expected = new List<SearchResult>
        {
            new("Example", 42, ["Example Alias"])
        }.AsReadOnly();

        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        await CreateCache(firstMemory).GetOrCreateAsync<IReadOnlyList<SearchResult>>(
            key,
            _ => Task.FromResult<IReadOnlyList<SearchResult>>(expected),
            MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<SearchResult>>());

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var cached = await CreateCache(secondMemory).GetOrCreateAsync<IReadOnlyList<SearchResult>>(
            key,
            _ => throw new InvalidOperationException("Persistent entry was not read."),
            MetadataCacheJsonSerializerContext.GetTypeInfo<IReadOnlyList<SearchResult>>());

        cached.Should().BeEquivalentTo(expected);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
        else if (File.Exists(_directory))
            File.Delete(_directory);
    }

    private MetadataCache CreateCache(
        IMemoryCache memoryCache,
        TimeProvider? timeProvider = null) =>
        new(
            memoryCache,
            defaultTtlMinutes: 5,
            persistentCacheDirectory: _directory,
            timeProvider: timeProvider);

    private static MetadataCacheKey CreateKey(string identity) =>
        new("tmdb", "movie-search", identity, "en-US", "1");

    private string GetOwnedDirectory() => Path.Combine(_directory, "metadata-v1");

    private string GetSingleEntryPath() =>
        Directory.GetFiles(GetOwnedDirectory(), "*.json").Single();

    private sealed record ProviderEnvelope(IReadOnlyList<string> Results);
}
