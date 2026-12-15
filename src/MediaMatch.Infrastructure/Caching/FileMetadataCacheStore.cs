using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>Stores persistent metadata entries as versioned JSON envelope files.</summary>
public sealed partial class FileMetadataCacheStore : IMetadataCacheStore
{
    private const string PersistentDirectoryName = "metadata-v1";
    private const string PurgePendingFileName = "purge.pending";
    private const string ClearLockFileName = "clear.lock";
    private static readonly TimeSpan _fileLockRetryDelay = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan _fileLockTimeout = TimeSpan.FromSeconds(2);
    private readonly string _persistentDirectory;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a file metadata cache store.</summary>
    public FileMetadataCacheStore(
        string? persistentCacheDirectory = null,
        ILogger? logger = null,
        TimeProvider? timeProvider = null)
    {
        var persistentRoot = persistentCacheDirectory ??
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MediaMatch",
                "cache");
        _persistentDirectory = Path.Combine(persistentRoot, PersistentDirectoryName);
        _logger = logger ?? NullLogger.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<bool> ValidateAsync(CancellationToken ct = default)
    {
        if (!TryEnsurePersistentDirectory())
            return false;

        await using var clearReadLock = await TryAcquireFileLockAsync(
            Path.Combine(_persistentDirectory, ClearLockFileName),
            ct,
            shared: true).ConfigureAwait(false);
        if (clearReadLock is null)
            return false;

        var purgeState = await TryReadPurgeStateAsync(ct).ConfigureAwait(false);
        if (!purgeState.Succeeded || purgeState.IsPending)
            return false;

        await using var generationLock = await TryAcquireFileLockAsync(
            Path.Combine(_persistentDirectory, "generation.lock"),
            ct).ConfigureAwait(false);
        return generationLock is not null &&
            (await TryReadGenerationAsync(ct).ConfigureAwait(false)).Succeeded;
    }

    /// <inheritdoc />
    public async Task<MetadataCacheStoreResult<T>> GetOrCreateAsync<T>(
        MetadataCacheKey key,
        Func<CancellationToken, Task<T>> factory,
        JsonTypeInfo<T> valueTypeInfo,
        TimeSpan ttl,
        Func<T, bool> isCacheable,
        Func<T, TimeSpan>? ttlSelector = null,
        CancellationToken ct = default)
    {
        if (!TryEnsurePersistentDirectory())
        {
            var transient = await factory(ct).ConfigureAwait(false);
            return CreateResult(transient, ttl, ttlSelector, isCacheable);
        }

        var fileName = key.GetFileName();
        await using var fileLock = await TryAcquireFileLockAsync(
            Path.Combine(_persistentDirectory, $"{fileName}.lock"),
            ct).ConfigureAwait(false);
        if (fileLock is null)
        {
            var transient = await factory(ct).ConfigureAwait(false);
            return CreateResult(transient, ttl, ttlSelector, isCacheable);
        }

        long generation;
        CacheReadResult<T> read;
        await using (var clearReadLock = await TryAcquireFileLockAsync(
            Path.Combine(_persistentDirectory, ClearLockFileName),
            ct,
            shared: true).ConfigureAwait(false))
        {
            if (clearReadLock is null)
            {
                var transient = await factory(ct).ConfigureAwait(false);
                return CreateResult(transient, ttl, ttlSelector, isCacheable);
            }

            var purgeState = await TryReadPurgeStateAsync(ct).ConfigureAwait(false);
            if (!purgeState.Succeeded || purgeState.IsPending)
            {
                var transient = await factory(ct).ConfigureAwait(false);
                return CreateResult(transient, ttl, ttlSelector, isCacheable);
            }

            await using var generationLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, "generation.lock"),
                ct).ConfigureAwait(false);
            if (generationLock is null)
            {
                var transient = await factory(ct).ConfigureAwait(false);
                return CreateResult(transient, ttl, ttlSelector, isCacheable);
            }

            var generationRead = await TryReadGenerationAsync(ct).ConfigureAwait(false);
            if (!generationRead.Succeeded)
            {
                var transient = await factory(ct).ConfigureAwait(false);
                return CreateResult(transient, ttl, ttlSelector, isCacheable);
            }

            generation = generationRead.Value;
            read = await TryReadPersistentAsync(
                key,
                generation,
                fileName,
                valueTypeInfo,
                isCacheable,
                ct).ConfigureAwait(false);
        }

        if (read.Found)
            return new MetadataCacheStoreResult<T>(
                read.Value,
                read.RemainingTtl,
                IsPersistent: true,
                WasPersistentHit: true);

        var value = await factory(ct).ConfigureAwait(false);
        if (!isCacheable(value))
            return new MetadataCacheStoreResult<T>(value, ttl);

        var requestedTtl = ttlSelector?.Invoke(value) ?? ttl;
        var policyTtl = MetadataCachePolicy.GetTtl(
            key,
            value,
            requestedTtl,
            _timeProvider.GetUtcNow(),
            true);
        await using var writeGenerationLock = await TryAcquireFileLockAsync(
            Path.Combine(_persistentDirectory, "generation.lock"),
            ct).ConfigureAwait(false);
        var persisted = false;
        if (writeGenerationLock is not null)
        {
            var writePurgeState = await TryReadPurgeStateAsync(ct).ConfigureAwait(false);
            if (writePurgeState.Succeeded && !writePurgeState.IsPending)
            {
                var currentGeneration = await TryReadGenerationAsync(ct).ConfigureAwait(false);
                if (currentGeneration.Succeeded && currentGeneration.Value == generation)
                {
                    await TryWritePersistentAsync(
                        key,
                        generation,
                        fileName,
                        value,
                        valueTypeInfo,
                        policyTtl,
                        ct).ConfigureAwait(false);
                    persisted = true;
                }
            }
        }

        return new MetadataCacheStoreResult<T>(value, policyTtl, persisted);
    }

    private static MetadataCacheStoreResult<T> CreateResult<T>(
        T value,
        TimeSpan ttl,
        Func<T, TimeSpan>? ttlSelector,
        Func<T, bool> isCacheable) =>
        new(
            value,
            isCacheable(value)
                ? ttlSelector?.Invoke(value) ?? ttl
                : ttl);

    /// <inheritdoc />
    public async Task<bool> ClearAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryEnsurePersistentDirectory())
            return false;

        try
        {
            await using var clearLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, ClearLockFileName),
                ct).ConfigureAwait(false);
            if (clearLock is null)
                return false;

            if (!await TryWritePurgeMarkerAsync(ct).ConfigureAwait(false))
                return false;

            await using var generationLock = await TryAcquireFileLockAsync(
                Path.Combine(_persistentDirectory, "generation.lock"),
                ct).ConfigureAwait(false);
            if (generationLock is null)
                return false;

            var generation = await TryReadGenerationAsync(ct).ConfigureAwait(false);
            if (!generation.Succeeded || generation.Value == long.MaxValue)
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

    /// <inheritdoc />
    public async Task<MetadataCacheStatistics> GetStatisticsAsync(
        CancellationToken ct = default)
    {
        if (!Directory.Exists(_persistentDirectory))
            return new MetadataCacheStatistics(0, 0, null, null, "file");

        long count = 0;
        long bytes = 0;
        DateTimeOffset? oldest = null;
        DateTimeOffset? newest = null;
        var providers = new Dictionary<string, (long Entries, long Bytes)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(_persistentDirectory, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    4096,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                var envelope = await JsonSerializer.DeserializeAsync(
                    stream,
                    FileMetadataCacheEnvelopeJsonContext.Default.PersistentEnvelope,
                    ct).ConfigureAwait(false);
                if (envelope is null || envelope.ExpiresAt <= _timeProvider.GetUtcNow())
                    continue;

                count++;
                var entryBytes = new FileInfo(path).Length;
                bytes += entryBytes;
                if (providers.TryGetValue(envelope.Provider, out var provider))
                    providers[envelope.Provider] =
                        (provider.Entries + 1, provider.Bytes + entryBytes);
                else
                    providers[envelope.Provider] = (1, entryBytes);
                var timestamp = envelope.CreatedAt == default
                    ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)
                    : envelope.CreatedAt;
                oldest = oldest is null || timestamp < oldest ? timestamp : oldest;
                newest = newest is null || timestamp > newest ? timestamp : newest;
            }
            catch (Exception ex) when (IsPersistentAccessFailure(ex) || ex is JsonException)
            {
                _logger.LogWarning(ex, "Ignoring invalid metadata cache statistics entry {Path}.", path);
            }
        }

        return new MetadataCacheStatistics(
            count,
            bytes,
            oldest,
            newest,
            "file",
            providers.ToDictionary(
                pair => pair.Key,
                pair => new MetadataCacheProviderStatistics(
                    pair.Value.Entries,
                    pair.Value.Bytes),
                StringComparer.OrdinalIgnoreCase));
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
                FileMetadataCacheEnvelopeJsonContext.Default.PersistentEnvelope,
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
            var now = _timeProvider.GetUtcNow();
            var envelope = new PersistentEnvelope
            {
                FormatVersion = PersistentEnvelope.CurrentFormatVersion,
                Generation = generation,
                Provider = key.Provider,
                Operation = key.Operation,
                Language = key.Language,
                SchemaVersion = key.SchemaVersion,
                CreatedAt = now,
                ExpiresAt = now.Add(ttl),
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
                    FileMetadataCacheEnvelopeJsonContext.Default.PersistentEnvelope,
                    ct).ConfigureAwait(false);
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
                "Persistent metadata cache is unavailable at {Directory}; using the provider.",
                _persistentDirectory);
            return false;
        }
    }

    private async Task<bool> TryWritePurgeMarkerAsync(CancellationToken ct)
    {
        try
        {
            await using var markerLock = await TryAcquireFileLockAsync(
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
            _logger.LogWarning(ex, "Unable to mark metadata cache invalidation pending.");
            return false;
        }
    }

    private async Task<PurgeStateResult> TryReadPurgeStateAsync(CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(
                Path.Combine(_persistentDirectory, PurgePendingFileName),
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
            _logger.LogWarning(ex, "Unable to read purge state; persistent data will be bypassed.");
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
            _logger.LogWarning(ex, "Unable to remove the metadata cache purge marker.");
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

            _logger.LogWarning("Unable to parse metadata cache generation; persistent cache reads will be bypassed.");
            return GenerationReadResult.Failed;
        }
        catch (FileNotFoundException)
        {
            return new GenerationReadResult(true, 0);
        }
        catch (Exception ex) when (IsPersistentAccessFailure(ex))
        {
            _logger.LogWarning(ex, "Unable to read metadata cache generation; persistent cache reads will be bypassed.");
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
                var bytes = System.Text.Encoding.UTF8.GetBytes(
                    generation.ToString(System.Globalization.CultureInfo.InvariantCulture));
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
                    _logger.LogWarning(ex, "Metadata cache file lock {Path} remained contended.", path);
                    return null;
                }

                await Task.Delay(
                    remaining < _fileLockRetryDelay ? remaining : _fileLockRetryDelay,
                    _timeProvider,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsPersistentAccessFailure(ex))
            {
                _logger.LogWarning(ex, "Unable to acquire metadata cache file lock {Path}.", path);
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

    private static bool IsExpectedLockContention(IOException exception) =>
        (exception.HResult & 0xFFFF) is 11 or 32 or 33;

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
            fileName[..32].All(static character =>
                character is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private readonly record struct GenerationReadResult(bool Succeeded, long Value)
    {
        public static GenerationReadResult Failed => new(false, 0);
    }

    private readonly record struct PurgeStateResult(bool Succeeded, bool IsPending)
    {
        public static PurgeStateResult Failed => new(false, false);
    }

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

        public DateTimeOffset CreatedAt { get; init; }

        public DateTimeOffset ExpiresAt { get; init; }

        public JsonElement Value { get; init; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(PersistentEnvelope))]
    private partial class FileMetadataCacheEnvelopeJsonContext : JsonSerializerContext;
}
