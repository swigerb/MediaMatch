using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>
/// Thread-safe metadata cache with process-local memory and optional persistent entries.
/// </summary>
public sealed partial class MetadataCache
{
    private const int EntryLockCount = 64;
    private const string PersistentDirectoryName = "metadata-v1";
    private const string PurgePendingFileName = "purge.pending";
    private const string ClearLockFileName = "clear.lock";
    private static readonly TimeSpan _fileLockRetryDelay = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan _fileLockTimeout = TimeSpan.FromSeconds(2);
    private readonly IMemoryCache _cache;
    private readonly TimeSpan _defaultTtl;
    private readonly string _persistentDirectory;
    private readonly ILogger<MetadataCache> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim[] _entryLocks;
    private readonly ConcurrentDictionary<string, byte> _trackedMemoryKeys = new(StringComparer.Ordinal);
    private readonly AsyncLocal<bool> _bypassForCurrentOperation = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataCache"/> class.
    /// </summary>
    /// <param name="cache">The underlying memory cache.</param>
    /// <param name="defaultTtlMinutes">Default time-to-live in minutes.</param>
    /// <param name="persistentCacheDirectory">
    /// Optional root directory for persistent cache data. Entries are stored below
    /// a dedicated versioned child directory.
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
        var persistentRoot = persistentCacheDirectory ??
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MediaMatch",
                "cache");
        _persistentDirectory = Path.Combine(persistentRoot, PersistentDirectoryName);
        _logger = logger ?? NullLogger<MetadataCache>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _entryLocks = Enumerable.Range(0, EntryLockCount)
            .Select(static _ => new SemaphoreSlim(1, 1))
            .ToArray();
    }

    /// <summary>
    /// Bypasses cache reads and writes in the current async operation until disposed.
    /// Concurrent operations retain their own policy; nested scopes restore the previous policy.
    /// </summary>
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
    /// <param name="isCacheable">
    /// Optional producer-defined predicate. The default accepts non-null values and
    /// non-empty collections; wrapper DTO producers must supply a predicate that
    /// rejects failed or semantically empty provider results.
    /// </param>
    /// <returns>The cached or newly created value.</returns>
    [RequiresUnreferencedCode(
        "Uses reflection-based JSON metadata. Use the JsonTypeInfo overload for trim-safe calls.")]
    public async Task<T> GetOrCreateAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        bool bypass = false,
        TimeSpan? ttl = null,
        CancellationToken ct = default,
        Func<T, bool>? isCacheable = null)
        => await GetOrCreateAsync(
            key,
            factory,
            GetReflectionTypeInfo<T>(),
            bypass,
            ttl,
            ct,
            isCacheable).ConfigureAwait(false);

    /// <summary>
    /// Gets a persistent cached value using source-generated JSON metadata.
    /// </summary>
    public async Task<T> GetOrCreateAsync<T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        JsonTypeInfo<T> valueTypeInfo,
        bool bypass = false,
        TimeSpan? ttl = null,
        CancellationToken ct = default,
        Func<T, bool>? isCacheable = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(valueTypeInfo);
        ct.ThrowIfCancellationRequested();

        if (bypass || _bypassForCurrentOperation.Value)
            return await factory(ct).ConfigureAwait(false);

        var entryTtl = GetTtl(ttl);
        var predicate = isCacheable ?? IsDefaultCacheable;
        var fileName = key.GetFileName();
        var memoryKey = $"persistent:{fileName}";
        var entryLock = GetEntryLock(fileName);

        await entryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!TryEnsurePersistentDirectory())
            {
                return await GetOrCreateTransientAsync(
                    memoryKey,
                    factory,
                    entryTtl,
                    predicate,
                    ct).ConfigureAwait(false);
            }

            using var fileLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, $"{fileName}.lock"),
                ct).ConfigureAwait(false);
            if (fileLock is null)
            {
                return await GetOrCreateTransientAsync(
                    memoryKey,
                    factory,
                    entryTtl,
                    predicate,
                    ct).ConfigureAwait(false);
            }

            long generation = 0;
            var useTransient = false;
            using (var clearReadLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, ClearLockFileName),
                ct,
                shared: true).ConfigureAwait(false))
            {
                if (clearReadLock is null)
                {
                    useTransient = true;
                }
                else
                {
                    var purgeState = await TryReadPurgeStateAsync(ct).ConfigureAwait(false);
                    if (!purgeState.Succeeded || purgeState.IsPending)
                    {
                        useTransient = true;
                    }
                    else
                    {
                        using var generationLock = await TryAcquireFileLockAsync(
                            Path.Combine(_persistentDirectory, "generation.lock"),
                            ct).ConfigureAwait(false);
                        if (generationLock is null)
                        {
                            useTransient = true;
                        }
                        else
                        {
                            var generationResult = await TryReadGenerationAsync(ct).ConfigureAwait(false);
                            if (!generationResult.Succeeded)
                            {
                                useTransient = true;
                            }
                            else
                            {
                                generation = generationResult.Value;
                                if (_cache.TryGetValue(memoryKey, out MemoryEntry<T>? memoryEntry) &&
                                    memoryEntry is not null &&
                                    memoryEntry.Generation == generation &&
                                    predicate(memoryEntry.Value))
                                {
                                    return memoryEntry.Value;
                                }

                                if (memoryEntry is not null)
                                    _cache.Remove(memoryKey);

                                var read = await TryReadPersistentAsync(
                                    key,
                                    generation,
                                    fileName,
                                    valueTypeInfo,
                                    predicate,
                                    ct).ConfigureAwait(false);
                                if (read.Found)
                                {
                                    SetMemoryValue(
                                        memoryKey,
                                        new MemoryEntry<T>(generation, read.Value),
                                        read.RemainingTtl);
                                    return read.Value;
                                }
                            }
                        }
                    }
                }
            }

            if (useTransient)
            {
                return await GetOrCreateTransientAsync(
                    memoryKey,
                    factory,
                    entryTtl,
                    predicate,
                    ct).ConfigureAwait(false);
            }

            var value = await factory(ct).ConfigureAwait(false);
            if (!predicate(value))
                return value;

            using var writeGenerationLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, "generation.lock"),
                ct).ConfigureAwait(false);
            if (writeGenerationLock is null)
            {
                SetMemoryValue(memoryKey, new MemoryEntry<T>(null, value), entryTtl);
                return value;
            }

            var writePurgeState = await TryReadPurgeStateAsync(ct).ConfigureAwait(false);
            if (!writePurgeState.Succeeded || writePurgeState.IsPending)
            {
                SetMemoryValue(memoryKey, new MemoryEntry<T>(null, value), entryTtl);
                return value;
            }

            var currentGeneration = await TryReadGenerationAsync(ct).ConfigureAwait(false);
            if (!currentGeneration.Succeeded)
            {
                SetMemoryValue(memoryKey, new MemoryEntry<T>(null, value), entryTtl);
                return value;
            }

            if (currentGeneration.Value == generation)
            {
                await TryWritePersistentAsync(
                    key,
                    generation,
                    fileName,
                    value,
                    valueTypeInfo,
                    entryTtl,
                    ct).ConfigureAwait(false);
                SetMemoryValue(
                    memoryKey,
                    new MemoryEntry<T>(generation, value),
                    entryTtl);
            }
            else
            {
                SetMemoryValue(memoryKey, new MemoryEntry<T>(null, value), entryTtl);
            }

            return value;
        }
        finally
        {
            entryLock.Release();
        }
    }

    /// <summary>
    /// Removes a specific entry from the in-memory cache.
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
    /// In-flight readers may still complete using the previous generation.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// True when persistent invalidation and removal both succeeded. False means
    /// persistent entries could not be fully cleared, even if memory was cleared;
    /// all cache instances bypass persistent data until a later clear succeeds.
    /// </returns>
    public async Task<bool> ClearAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        foreach (var memoryKey in _trackedMemoryKeys.Keys)
        {
            _cache.Remove(memoryKey);
            _trackedMemoryKeys.TryRemove(memoryKey, out _);
        }

        if (!TryEnsurePersistentDirectory())
            return false;

        try
        {
            using var clearLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, ClearLockFileName),
                ct).ConfigureAwait(false);
            if (clearLock is null)
                return false;

            if (!await TryWritePurgeMarkerAsync(ct).ConfigureAwait(false))
                return false;

            using var generationLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, "generation.lock"),
                ct).ConfigureAwait(false);
            if (generationLock is null)
                return false;

            var generation = await TryReadGenerationAsync(ct).ConfigureAwait(false);
            if (!generation.Succeeded)
                return false;
            if (generation.Value == long.MaxValue)
                return false;

            await WriteGenerationAsync(generation.Value + 1, ct).ConfigureAwait(false);

            var cleared = true;
            foreach (var file in Directory.EnumerateFiles(
                _persistentDirectory,
                "*",
                SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                if (IsOwnedCacheFile(Path.GetFileName(file)))
                    cleared &= TryDeleteFile(file);
            }

            if (!cleared)
                _logger.LogWarning("Some persistent metadata cache files could not be removed.");
            else if (!TryRemovePurgeMarker())
                cleared = false;

            return cleared;
        }
        catch (Exception ex) when (IsPersistentAccessFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Unable to clear persistent metadata cache data in {Directory}.",
                _persistentDirectory);
            return false;
        }
    }

    private async Task<T> GetOrCreateTransientAsync<T>(
        string memoryKey,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan ttl,
        Func<T, bool> isCacheable,
        CancellationToken ct)
    {
        if (_cache.TryGetValue(memoryKey, out MemoryEntry<T>? memoryEntry) &&
            memoryEntry is not null &&
            memoryEntry.Generation is null &&
            isCacheable(memoryEntry.Value))
        {
            return memoryEntry.Value;
        }

        if (memoryEntry is not null)
            _cache.Remove(memoryKey);

        var value = await factory(ct).ConfigureAwait(false);
        if (isCacheable(value))
            SetMemoryValue(memoryKey, new MemoryEntry<T>(null, value), ttl);

        return value;
    }

    private async Task<CacheReadResult<T>> TryReadPersistentAsync<T>(
        MetadataCacheKey key,
        long generation,
        string fileName,
        JsonTypeInfo<T> valueTypeInfo,
        Func<T, bool> isCacheable,
        CancellationToken ct)
    {
        var path = Path.Combine(_persistentDirectory, fileName);
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var envelope = await JsonSerializer.DeserializeAsync(
                stream,
                MetadataCacheEnvelopeJsonContext.Default.PersistentEnvelope,
                ct).ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow();

            if (envelope is null ||
                envelope.FormatVersion != PersistentEnvelope.CurrentFormatVersion ||
                envelope.Generation != generation ||
                !string.Equals(envelope.Provider, key.Provider, StringComparison.Ordinal) ||
                !string.Equals(envelope.Operation, key.Operation, StringComparison.Ordinal) ||
                !string.Equals(envelope.Language, key.Language, StringComparison.Ordinal) ||
                !string.Equals(envelope.SchemaVersion, key.SchemaVersion, StringComparison.Ordinal) ||
                envelope.ExpiresAt <= now)
            {
                TryDeleteFile(path);
                return CacheReadResult<T>.Miss;
            }

            var value = envelope.Value.Deserialize(valueTypeInfo);
            if (value is null || !isCacheable(value))
            {
                TryDeleteFile(path);
                return CacheReadResult<T>.Miss;
            }

            return new CacheReadResult<T>(true, value, envelope.ExpiresAt - now);
        }
        catch (FileNotFoundException)
        {
            return CacheReadResult<T>.Miss;
        }
        catch (Exception ex) when (
            ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                ex,
                "Ignoring invalid or unreadable metadata cache entry for provider {Provider} operation {Operation}.",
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
        JsonTypeInfo<T> valueTypeInfo,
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
                Value = JsonSerializer.SerializeToElement(value, valueTypeInfo)
            };

            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                        stream,
                        envelope,
                        MetadataCacheEnvelopeJsonContext.Default.PersistentEnvelope,
                        ct)
                    .ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception ex) when (IsPersistentWriteFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Unable to persist metadata cache entry for provider {Provider} operation {Operation}.",
                key.Provider,
                key.Operation);
        }
        finally
        {
            TryDeleteFile(tempPath);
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

    [RequiresUnreferencedCode(
        "Uses reflection-based JSON metadata. Use the JsonTypeInfo overload for trim-safe calls.")]
    private static JsonTypeInfo<T> GetReflectionTypeInfo<T>()
    {
        var options = new JsonSerializerOptions(JsonSerializerOptions.Default)
        {
            PropertyNameCaseInsensitive = true
        };
        return (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
    }

    private TimeSpan GetTtl(TimeSpan? ttl)
    {
        var result = ttl ?? _defaultTtl;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(result, TimeSpan.Zero);
        return result;
    }

    private bool TryEnsurePersistentDirectory()
    {
        try
        {
            Directory.CreateDirectory(_persistentDirectory);
            return true;
        }
        catch (Exception ex) when (IsPersistentAccessFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Persistent metadata cache is unavailable at {Directory}; using memory and the provider.",
                _persistentDirectory);
            return false;
        }
    }

    private async Task<bool> TryWritePurgeMarkerAsync(CancellationToken ct)
    {
        try
        {
            using var markerLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, PurgePendingFileName),
                ct,
                writeThrough: true).ConfigureAwait(false);
            if (markerLock is null)
                return false;

            markerLock.Position = 0;
            await markerLock.WriteAsync(new byte[] { 1 }, ct).ConfigureAwait(false);
            await markerLock.FlushAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (IsPersistentAccessFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Unable to durably mark metadata cache invalidation pending in {Directory}.",
                _persistentDirectory);
            return false;
        }
    }

    private async Task<PurgeStateResult> TryReadPurgeStateAsync(CancellationToken ct)
    {
        var path = Path.Combine(_persistentDirectory, PurgePendingFileName);
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                1,
                FileOptions.Asynchronous);
            return new PurgeStateResult(true, true);
        }
        catch (FileNotFoundException)
        {
            return new PurgeStateResult(true, false);
        }
        catch (Exception ex) when (IsPersistentAccessFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Unable to determine whether metadata cache invalidation is pending; bypassing persistent data.");
            return PurgeStateResult.Failed;
        }
    }

    private bool TryRemovePurgeMarker()
    {
        try
        {
            File.Delete(Path.Combine(_persistentDirectory, PurgePendingFileName));
            return true;
        }
        catch (Exception ex) when (IsPersistentAccessFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Unable to remove the metadata cache purge marker in {Directory}.",
                _persistentDirectory);
            return false;
        }
    }

    private async Task<GenerationReadResult> TryReadGenerationAsync(CancellationToken ct)
    {
        var path = Path.Combine(_persistentDirectory, "generation.txt");
        try
        {
            var value = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            if (long.TryParse(
                value,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var generation) &&
                generation >= 0)
            {
                return new GenerationReadResult(true, generation);
            }

            _logger.LogWarning(
                "Unable to parse metadata cache generation; persistent cache reads will be bypassed.");
            return GenerationReadResult.Failed;
        }
        catch (FileNotFoundException)
        {
            return new GenerationReadResult(true, 0);
        }
        catch (Exception ex) when (IsPersistentAccessFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Unable to read metadata cache generation; persistent cache reads will be bypassed.");
            return GenerationReadResult.Failed;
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

    private async Task<FileStream?> TryAcquireFileLockAsync(
        string path,
        CancellationToken ct,
        bool writeThrough = false,
        bool shared = false)
    {
        var deadline = _timeProvider.GetUtcNow().Add(_fileLockTimeout);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    shared ? FileAccess.Read : FileAccess.ReadWrite,
                    shared ? FileShare.Read : FileShare.None,
                    1,
                    FileOptions.Asynchronous |
                        (writeThrough ? FileOptions.WriteThrough : FileOptions.None));
            }
            catch (IOException ex) when (IsExpectedLockContention(ex))
            {
                var remaining = deadline - _timeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                {
                    _logger.LogWarning(
                        ex,
                        "Metadata cache file lock {Path} remained contended; using memory and the provider.",
                        path);
                    return null;
                }

                await Task.Delay(
                    remaining < _fileLockRetryDelay ? remaining : _fileLockRetryDelay,
                    _timeProvider,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsPersistentAccessFailure(ex))
            {
                _logger.LogWarning(
                    ex,
                    "Unable to acquire metadata cache file lock {Path}; using memory and the provider.",
                    path);
                return null;
            }
        }
    }

    private bool TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Unable to delete metadata cache file {Path}.", path);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Unable to delete metadata cache file {Path}.", path);
            return false;
        }
    }

    private SemaphoreSlim GetEntryLock(string key) =>
        _entryLocks[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)_entryLocks.Length];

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

    private static bool IsExpectedLockContention(IOException exception)
    {
        var errorCode = exception.HResult & 0xFFFF;
        return errorCode is 11 or 32 or 33;
    }

    private static bool IsPersistentAccessFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static bool IsPersistentWriteFailure(Exception exception) =>
        exception is JsonException or NotSupportedException or IOException or UnauthorizedAccessException;

    private static bool IsOwnedCacheFile(string fileName)
    {
        if (MetadataCacheKey.IsOwnedEntryFileName(fileName))
            return true;

        return fileName.Length == 36 &&
            fileName.EndsWith(".tmp", StringComparison.Ordinal) &&
            IsLowerHex(fileName, 32);
    }

    private static bool IsLowerHex(string value, int length)
    {
        for (var index = 0; index < length; index++)
        {
            var character = value[index];
            if (character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
                return false;
        }

        return true;
    }

    private readonly record struct GenerationReadResult(bool Succeeded, long Value)
    {
        public static GenerationReadResult Failed => new(false, 0);
    }

    private readonly record struct PurgeStateResult(bool Succeeded, bool IsPending)
    {
        public static PurgeStateResult Failed => new(false, false);
    }

    private sealed record MemoryEntry<T>(long? Generation, T Value);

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

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(PersistentEnvelope))]
    private partial class MetadataCacheEnvelopeJsonContext : JsonSerializerContext;
}
