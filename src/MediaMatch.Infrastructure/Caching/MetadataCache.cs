using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>
/// Thread-safe metadata cache with process-local memory and optional persistent entries.
/// </summary>
public sealed class MetadataCache
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IMemoryCache _cache;
    private readonly TimeSpan _defaultTtl;
    private readonly string _persistentDirectory;
    private readonly ILogger<MetadataCache> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _entryLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _trackedMemoryKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataCache"/> class.
    /// </summary>
    /// <param name="cache">The underlying memory cache.</param>
    /// <param name="defaultTtlMinutes">Default time-to-live in minutes.</param>
    /// <param name="persistentCacheDirectory">
    /// Optional persistent cache directory. Defaults to
    /// <c>%LOCALAPPDATA%/MediaMatch/cache</c>.
    /// </param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="timeProvider">Optional time source.</param>
    public MetadataCache(
        IMemoryCache cache,
        int defaultTtlMinutes = 60,
        string? persistentCacheDirectory = null,
        ILogger<MetadataCache>? logger = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentOutOfRangeException.ThrowIfLessThan(defaultTtlMinutes, 1);

        _cache = cache;
        _defaultTtl = TimeSpan.FromMinutes(defaultTtlMinutes);
        _persistentDirectory = persistentCacheDirectory ??
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MediaMatch",
                "cache");
        _logger = logger ?? NullLogger<MetadataCache>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Gets an in-memory cached value or creates it asynchronously using the provided factory.
    /// </summary>
    /// <typeparam name="T">The type of the cached value.</typeparam>
    /// <param name="key">The cache key.</param>
    /// <param name="factory">An async factory to produce the value on cache miss.</param>
    /// <param name="ttl">Optional time-to-live override; uses the default TTL when <see langword="null"/>.</param>
    /// <returns>The cached or newly created value.</returns>
    public async Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan? ttl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        var entryTtl = GetTtl(ttl);
        var memoryKey = $"legacy:{key}";
        if (_cache.TryGetValue(memoryKey, out T? cached) && cached is not null)
            return cached;

        var entryLock = _entryLocks.GetOrAdd(memoryKey, static _ => new SemaphoreSlim(1, 1));
        await entryLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(memoryKey, out cached) && cached is not null)
                return cached;

            var value = await factory().ConfigureAwait(false);
            SetMemoryValue(memoryKey, value, entryTtl);
            return value;
        }
        finally
        {
            entryLock.Release();
        }
    }

    /// <summary>
    /// Gets a persistent cached value or creates it from the provider.
    /// </summary>
    /// <typeparam name="T">The type of the cached value.</typeparam>
    /// <param name="key">Structured cache identity.</param>
    /// <param name="factory">Factory invoked for a cache miss.</param>
    /// <param name="bypass">
    /// When true, neither reads nor writes memory or persistent cache entries.
    /// </param>
    /// <param name="ttl">Optional time-to-live override.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The cached or newly created value.</returns>
    public async Task<T> GetOrCreateAsync<T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        bool bypass = false,
        TimeSpan? ttl = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);
        ct.ThrowIfCancellationRequested();

        if (bypass)
            return await factory(ct).ConfigureAwait(false);

        var entryTtl = GetTtl(ttl);
        var fileName = key.GetFileName();
        var memoryKey = $"persistent:{fileName}";
        var generation = await ReadGenerationAsync(ct).ConfigureAwait(false);

        if (_cache.TryGetValue(memoryKey, out MemoryEntry<T>? memoryEntry) &&
            memoryEntry is not null &&
            memoryEntry.Generation == generation)
        {
            return memoryEntry.Value;
        }

        if (memoryEntry is not null)
            _cache.Remove(memoryKey);

        var entryLock = _entryLocks.GetOrAdd(fileName, static _ => new SemaphoreSlim(1, 1));
        await entryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            generation = await ReadGenerationAsync(ct).ConfigureAwait(false);
            if (_cache.TryGetValue(memoryKey, out memoryEntry) &&
                memoryEntry is not null &&
                memoryEntry.Generation == generation)
            {
                return memoryEntry.Value;
            }

            Directory.CreateDirectory(_persistentDirectory);
            using var fileLock = await AcquireFileLockAsync(
                Path.Combine(_persistentDirectory, $"{fileName}.lock"),
                ct).ConfigureAwait(false);

            var read = await TryReadPersistentAsync<T>(key, generation, fileName, ct)
                .ConfigureAwait(false);
            if (read.Found)
            {
                SetMemoryValue(
                    memoryKey,
                    new MemoryEntry<T>(generation, read.Value),
                    read.RemainingTtl);
                return read.Value;
            }

            var value = await factory(ct).ConfigureAwait(false);
            var currentGeneration = await ReadGenerationAsync(ct).ConfigureAwait(false);
            if (currentGeneration == generation)
            {
                await TryWritePersistentAsync(key, generation, fileName, value, entryTtl, ct)
                    .ConfigureAwait(false);
                SetMemoryValue(memoryKey, new MemoryEntry<T>(generation, value), entryTtl);
            }

            return value;
        }
        finally
        {
            entryLock.Release();
        }
    }

    /// <summary>
    /// Removes a specific entry from the cache.
    /// </summary>
    /// <param name="key">The cache key to remove.</param>
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var memoryKey = $"legacy:{key}";
        _cache.Remove(memoryKey);
        _trackedMemoryKeys.TryRemove(memoryKey, out _);
    }

    /// <summary>
    /// Clears all memory and persistent metadata entries owned by this cache.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    public async Task ClearAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        foreach (var memoryKey in _trackedMemoryKeys.Keys)
        {
            _cache.Remove(memoryKey);
            _trackedMemoryKeys.TryRemove(memoryKey, out _);
        }

        Directory.CreateDirectory(_persistentDirectory);
        using var generationLock = await AcquireFileLockAsync(
            Path.Combine(_persistentDirectory, "generation.lock"),
            ct).ConfigureAwait(false);
        var generation = await ReadGenerationWithoutLockAsync(ct).ConfigureAwait(false);
        await WriteGenerationAsync(generation + 1, ct).ConfigureAwait(false);

        foreach (var file in Directory.EnumerateFiles(_persistentDirectory, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            TryDeleteFile(file);
        }

        foreach (var file in Directory.EnumerateFiles(_persistentDirectory, "*.tmp"))
        {
            ct.ThrowIfCancellationRequested();
            TryDeleteFile(file);
        }
    }

    private async Task<CacheReadResult<T>> TryReadPersistentAsync<T>(
        MetadataCacheKey key,
        long generation,
        string fileName,
        CancellationToken ct)
    {
        var path = Path.Combine(_persistentDirectory, fileName);
        if (!File.Exists(path))
            return CacheReadResult<T>.Miss;

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var envelope = await JsonSerializer.DeserializeAsync<PersistentEnvelope>(
                stream,
                _jsonOptions,
                ct).ConfigureAwait(false);

            if (envelope is null ||
                envelope.FormatVersion != PersistentEnvelope.CurrentFormatVersion ||
                envelope.Generation != generation ||
                !string.Equals(envelope.Provider, key.Provider, StringComparison.Ordinal) ||
                !string.Equals(envelope.Operation, key.Operation, StringComparison.Ordinal) ||
                !string.Equals(envelope.Language, key.Language, StringComparison.Ordinal) ||
                !string.Equals(envelope.SchemaVersion, key.SchemaVersion, StringComparison.Ordinal) ||
                envelope.ExpiresAt <= _timeProvider.GetUtcNow())
            {
                TryDeleteFile(path);
                return CacheReadResult<T>.Miss;
            }

            var value = envelope.Value.Deserialize<T>(_jsonOptions);
            return value is null
                ? CacheReadResult<T>.Miss
                : new CacheReadResult<T>(
                    true,
                    value,
                    envelope.ExpiresAt - _timeProvider.GetUtcNow());
        }
        catch (Exception ex) when (
            ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                ex,
                "Ignoring invalid metadata cache entry for provider {Provider} operation {Operation}.",
                key.Provider,
                key.Operation);
            TryDeleteFile(path);
            return CacheReadResult<T>.Miss;
        }
    }

    private async Task TryWritePersistentAsync<T>(
        MetadataCacheKey key,
        long generation,
        string fileName,
        T value,
        TimeSpan ttl,
        CancellationToken ct)
    {
        var path = Path.Combine(_persistentDirectory, fileName);
        var tempPath = Path.Combine(_persistentDirectory, $"{Guid.NewGuid():N}.tmp");

        try
        {
            var envelope = new PersistentEnvelope
            {
                FormatVersion = PersistentEnvelope.CurrentFormatVersion,
                Generation = generation,
                Provider = key.Provider,
                Operation = key.Operation,
                Language = key.Language,
                SchemaVersion = key.SchemaVersion,
                ExpiresAt = _timeProvider.GetUtcNow().Add(ttl),
                Value = JsonSerializer.SerializeToElement(value, _jsonOptions)
            };

            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, envelope, _jsonOptions, ct)
                    .ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception ex) when (
            ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(tempPath);
            _logger.LogWarning(
                ex,
                "Unable to persist metadata cache entry for provider {Provider} operation {Operation}.",
                key.Provider,
                key.Operation);
        }
    }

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

    private TimeSpan GetTtl(TimeSpan? ttl)
    {
        var result = ttl ?? _defaultTtl;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(result, TimeSpan.Zero);
        return result;
    }

    private async Task<long> ReadGenerationAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_persistentDirectory))
            return 0;

        return await ReadGenerationWithoutLockAsync(ct).ConfigureAwait(false);
    }

    private async Task<long> ReadGenerationWithoutLockAsync(CancellationToken ct)
    {
        var path = Path.Combine(_persistentDirectory, "generation.txt");
        if (!File.Exists(path))
            return 0;

        try
        {
            var value = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            return long.TryParse(value, out var generation) && generation >= 0
                ? generation
                : 0;
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Unable to read metadata cache generation; using generation zero.");
            return 0;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Unable to access metadata cache generation; using generation zero.");
            return 0;
        }
    }

    private async Task WriteGenerationAsync(long generation, CancellationToken ct)
    {
        var path = Path.Combine(_persistentDirectory, "generation.txt");
        var tempPath = Path.Combine(_persistentDirectory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(generation.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static async Task<IDisposable> AcquireFileLockAsync(string path, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                await Task.Delay(10, ct).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(10, ct).ConfigureAwait(false);
            }
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Unable to delete metadata cache file {Path}.", path);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Unable to delete metadata cache file {Path}.", path);
        }
    }

    private sealed record MemoryEntry<T>(long Generation, T Value);

    private sealed record CacheReadResult<T>(bool Found, T Value, TimeSpan RemainingTtl = default)
    {
        public static CacheReadResult<T> Miss => new(false, default!);
    }

    private sealed class PersistentEnvelope
    {
        public const int CurrentFormatVersion = 1;

        public int FormatVersion { get; init; }

        public long Generation { get; init; }

        public string Provider { get; init; } = string.Empty;

        public string Operation { get; init; } = string.Empty;

        public string Language { get; init; } = string.Empty;

        public string SchemaVersion { get; init; } = string.Empty;

        public DateTimeOffset ExpiresAt { get; init; }

        public JsonElement Value { get; init; }
    }
}
