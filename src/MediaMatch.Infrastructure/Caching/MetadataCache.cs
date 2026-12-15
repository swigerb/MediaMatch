using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>Thread-safe metadata cache with process-local memory and persistent storage.</summary>
public sealed class MetadataCache : IProviderCacheStatistics
{
    private const int DefaultEntryLockCount = 64;
    private readonly IMemoryCache _cache;
    private readonly IMetadataCacheStore _store;
    private readonly TimeSpan _defaultTtl;
    private readonly ILogger<MetadataCache> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim[] _entryLocks;
    private readonly ConcurrentDictionary<string, byte> _trackedMemoryKeys = new(StringComparer.Ordinal);
    private readonly AsyncLocal<bool> _bypassForCurrentOperation = new();
    private long _clearGeneration;

    /// <summary>Initializes a new metadata cache.</summary>
    public MetadataCache(
        IMemoryCache cache,
        int defaultTtlMinutes = 60,
        string? persistentCacheDirectory = null,
        ILogger<MetadataCache>? logger = null,
        TimeProvider? timeProvider = null,
        IMetadataCacheStore? store = null)
        : this(
            cache,
            defaultTtlMinutes,
            persistentCacheDirectory,
            logger,
            timeProvider,
            store,
            DefaultEntryLockCount)
    {
    }

    internal MetadataCache(
        IMemoryCache cache,
        int defaultTtlMinutes,
        string? persistentCacheDirectory,
        ILogger<MetadataCache>? logger,
        TimeProvider? timeProvider,
        IMetadataCacheStore? store,
        int entryLockCount)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentOutOfRangeException.ThrowIfLessThan(defaultTtlMinutes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(entryLockCount, 1);

        _cache = cache;
        _defaultTtl = TimeSpan.FromMinutes(defaultTtlMinutes);
        _logger = logger ?? NullLogger<MetadataCache>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _store = store ?? new FileMetadataCacheStore(
            persistentCacheDirectory,
            _logger,
            _timeProvider);
        _entryLocks = Enumerable.Range(0, entryLockCount)
            .Select(static _ => new SemaphoreSlim(1, 1))
            .ToArray();
    }

    /// <summary>Bypasses cache reads and writes in the current asynchronous flow.</summary>
    public IDisposable BeginBypassScope()
    {
        var previous = _bypassForCurrentOperation.Value;
        _bypassForCurrentOperation.Value = true;
        return new BypassScope(_bypassForCurrentOperation, previous);
    }

    private sealed class BypassScope(AsyncLocal<bool> state, bool previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            state.Value = previous;
            _disposed = true;
        }
    }

    /// <summary>Gets an in-memory value or creates it asynchronously.</summary>
    public async Task<T> GetOrCreateAsync<T>(
        string key,
        Func<Task<T>> factory,
        TimeSpan? ttl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        if (_bypassForCurrentOperation.Value)
            return await factory().ConfigureAwait(false);

        var entryTtl = GetTtl(ttl);
        var memoryKey = $"legacy:{key}";
        if (_cache.TryGetValue(memoryKey, out T? cached) && IsDefaultCacheable(cached))
            return cached!;

        var entryLock = GetEntryLock(memoryKey);
        await entryLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(memoryKey, out cached) && IsDefaultCacheable(cached))
                return cached!;

            var value = await factory().ConfigureAwait(false);
            if (IsDefaultCacheable(value))
                SetMemoryValue(memoryKey, value, entryTtl);

            return value;
        }
        finally
        {
            entryLock.Release();
        }
    }

    /// <summary>Gets a persistent cached value or creates it using reflection metadata.</summary>
    [RequiresUnreferencedCode(
        "Uses reflection-based JSON metadata. Use the JsonTypeInfo overload for trim-safe calls.")]
    public async Task<T> GetOrCreateAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        bool bypass = false,
        TimeSpan? ttl = null,
        CancellationToken ct = default,
        Func<T, bool>? isCacheable = null,
        Func<T, TimeSpan>? ttlSelector = null)
        => await GetOrCreateAsync(
            key,
            factory,
            GetReflectionTypeInfo<T>(),
            bypass,
            ttl,
            ct,
            isCacheable,
            ttlSelector).ConfigureAwait(false);

    /// <summary>Gets a persistent cached value using source-generated JSON metadata.</summary>
    public async Task<T> GetOrCreateAsync<T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        JsonTypeInfo<T> valueTypeInfo,
        bool bypass = false,
        TimeSpan? ttl = null,
        CancellationToken ct = default,
        Func<T, bool>? isCacheable = null,
        Func<T, TimeSpan>? ttlSelector = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(valueTypeInfo);
        ct.ThrowIfCancellationRequested();

        if (bypass || _bypassForCurrentOperation.Value)
            return await factory(ct).ConfigureAwait(false);

        var entryTtl = GetTtl(ttl);
        var predicate = isCacheable ?? IsDefaultCacheable;
        var memoryKey = $"persistent:{key.GetStorageKey()}";
        var entryLock = GetEntryLock(memoryKey);

        await entryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var activity = StartCacheLookup(key);
            if (_cache.TryGetValue(memoryKey, out MemoryEntry<T>? cached) &&
                cached is not null &&
                predicate(cached.Value) &&
                (!cached.IsPersistent || await _store.ValidateAsync(ct).ConfigureAwait(false)))
            {
                MediaMatchTelemetry.SetTag(activity, "cache.hit", true);
                return cached.Value;
            }

            if (cached is not null)
                _cache.Remove(memoryKey);

            var clearGeneration = Interlocked.Read(ref _clearGeneration);
            var stored = await _store.GetOrCreateAsync(
                key,
                async token =>
                {
                    var value = await factory(token).ConfigureAwait(false);
                    return value;
                },
                valueTypeInfo,
                entryTtl,
                predicate,
                ttlSelector,
                ct).ConfigureAwait(false);

            if (predicate(stored.Value) &&
                clearGeneration == Interlocked.Read(ref _clearGeneration))
            {
                var policyTtl = MetadataCachePolicy.GetTtl(
                    key,
                    stored.Value,
                    stored.RemainingTtl,
                    _timeProvider.GetUtcNow(),
                    predicate(stored.Value));
                SetMemoryValue(
                    memoryKey,
                    new MemoryEntry<T>(stored.Value, stored.IsPersistent),
                    policyTtl);
            }

            MediaMatchTelemetry.SetTag(activity, "cache.hit", stored.WasPersistentHit);
            return stored.Value;
        }
        finally
        {
            entryLock.Release();
        }
    }

    /// <summary>Removes a legacy in-memory cache entry.</summary>
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var memoryKey = $"legacy:{key}";
        _cache.Remove(memoryKey);
        _trackedMemoryKeys.TryRemove(memoryKey, out _);
    }

    /// <summary>Clears all memory and persistent metadata entries owned by this cache.</summary>
    public async Task<bool> ClearAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _clearGeneration);
        foreach (var memoryKey in _trackedMemoryKeys.Keys)
        {
            _cache.Remove(memoryKey);
            _trackedMemoryKeys.TryRemove(memoryKey, out _);
        }

        return await _store.ClearAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Gets persistent cache storage statistics.</summary>
    public Task<MetadataCacheStatistics> GetStatisticsAsync(CancellationToken ct = default) =>
        _store.GetStatisticsAsync(ct);

    /// <inheritdoc />
    public async Task<ProviderCacheStatistics> GetProviderStatisticsAsync(
        CancellationToken ct = default)
    {
        var statistics = await GetStatisticsAsync(ct).ConfigureAwait(false);
        return new ProviderCacheStatistics(
            statistics.ByProvider
                .ToDictionary(
                    pair => pair.Key,
                    pair => new ProviderCacheEntryStatistics(
                        pair.Value.EntryCount,
                        pair.Value.TotalBytes),
                    StringComparer.OrdinalIgnoreCase));
    }

    private static JsonTypeInfo<T> GetReflectionTypeInfo<T>()
    {
        var options = new JsonSerializerOptions(JsonSerializerOptions.Default)
        {
            PropertyNameCaseInsensitive = true
        };
        return (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
    }

    private static bool IsDefaultCacheable<T>(T value)
    {
        if (value is null)
            return false;

        return value switch
        {
            string => true,
            ICollection collection => collection.Count > 0,
            IEnumerable enumerable => HasAny(enumerable),
            _ => true
        };
    }

    private static bool HasAny(IEnumerable values)
    {
        var enumerator = values.GetEnumerator();
        try
        {
            return enumerator.MoveNext();
        }
        finally
        {
            (enumerator as IDisposable)?.Dispose();
        }
    }

    private TimeSpan GetTtl(TimeSpan? ttl)
    {
        var result = ttl ?? _defaultTtl;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(result, TimeSpan.Zero);
        return result;
    }

    private SemaphoreSlim GetEntryLock(string key) =>
        _entryLocks[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)_entryLocks.Length];

    private void SetMemoryValue<T>(string memoryKey, T value, TimeSpan ttl)
    {
        _trackedMemoryKeys[memoryKey] = 0;
        _cache.Set(
            memoryKey,
            value,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ttl
            });
    }

    private static Activity? StartCacheLookup(MetadataCacheKey key)
    {
        var activity = MediaMatchTelemetry.Source.StartActivity(
            MediaMatchTelemetry.CacheLookup);
        MediaMatchTelemetry.SetTag(activity, "provider.id", key.Provider);
        MediaMatchTelemetry.SetTag(activity, "media.kind", GetMediaKind(key.Operation));
        return activity;
    }

    private static string GetMediaKind(string operation) =>
        operation.Contains("episode", StringComparison.OrdinalIgnoreCase) ||
        operation.Contains("series", StringComparison.OrdinalIgnoreCase)
            ? "tv"
            : operation.Contains("movie", StringComparison.OrdinalIgnoreCase)
                ? "movie"
                : "unknown";

    private sealed record MemoryEntry<T>(T Value, bool IsPersistent);
}
