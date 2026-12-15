using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MediaMatch.Infrastructure.Caching;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Sqlite;

/// <summary>Stores compressed metadata payloads in a profile-local SQLite database.</summary>
public sealed class SqliteMetadataCacheStore : IMetadataCacheStore, IDisposable
{
    private const int CurrentSchemaVersion = 1;
    private const int EntryLockCount = 64;
    private readonly string _cacheRoot;
    private readonly string _databasePath;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SqliteMetadataCacheStore> _logger;
    private readonly SemaphoreSlim _initializationLock = new(1, 1);
    private readonly SemaphoreSlim[] _entryLocks =
        Enumerable.Range(0, EntryLockCount)
            .Select(static _ => new SemaphoreSlim(1, 1))
            .ToArray();
    private bool _initialized;
    private bool _available;

    /// <summary>Initializes a SQLite metadata cache store.</summary>
    public SqliteMetadataCacheStore(
        string? persistentCacheDirectory = null,
        TimeProvider? timeProvider = null,
        ILogger<SqliteMetadataCacheStore>? logger = null)
    {
        _cacheRoot = persistentCacheDirectory ??
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MediaMatch",
                "cache");
        _databasePath = Path.Combine(_cacheRoot, "metadata.db");
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions
            .NullLogger<SqliteMetadataCacheStore>.Instance;
    }

    /// <inheritdoc />
    public async Task<bool> ValidateAsync(CancellationToken ct = default) =>
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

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
        if (!await EnsureInitializedAsync(ct).ConfigureAwait(false))
        {
            var transient = await factory(ct).ConfigureAwait(false);
            return new MetadataCacheStoreResult<T>(
                transient,
                isCacheable(transient) ? ttlSelector?.Invoke(transient) ?? ttl : ttl);
        }

        var entryLock = GetEntryLock(key.GetStorageKey());
        await entryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var read = await TryReadAsync(key, valueTypeInfo, isCacheable, ct).ConfigureAwait(false);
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
            var persisted = await TryWriteAsync(
                key,
                value,
                valueTypeInfo,
                policyTtl,
                ct).ConfigureAwait(false);
            return new MetadataCacheStoreResult<T>(value, policyTtl, persisted);
        }
        finally
        {
            entryLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> ClearAsync(CancellationToken ct = default)
    {
        if (!await EnsureInitializedAsync(ct).ConfigureAwait(false))
            return false;

        try
        {
            await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM provider_cache;";
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await CleanupLegacyFilesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (IsSqliteAccessFailure(ex))
        {
            _logger.LogWarning(ex, "Unable to clear SQLite metadata cache {Path}.", _databasePath);
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<MetadataCacheStatistics> GetStatisticsAsync(
        CancellationToken ct = default)
    {
        if (!await EnsureInitializedAsync(ct).ConfigureAwait(false))
            return new MetadataCacheStatistics(0, 0, null, null, "sqlite-unavailable");

        try
        {
            await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT COUNT(*), COALESCE(SUM(length(payload)), 0),
                       MIN(created_utc), MAX(created_utc)
                FROM provider_cache;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                return new MetadataCacheStatistics(0, 0, null, null, "sqlite");

            var count = reader.GetInt64(0);
            var bytes = reader.GetInt64(1);
            var oldest = reader.IsDBNull(2)
                ? (DateTimeOffset?)null
                : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(2));
            var newest = reader.IsDBNull(3)
                ? (DateTimeOffset?)null
                : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(3));
            var providers = new Dictionary<string, MetadataCacheProviderStatistics>(
                StringComparer.OrdinalIgnoreCase);
            await using var providerCommand = connection.CreateCommand();
            providerCommand.CommandText =
                """
                SELECT provider, COUNT(*), COALESCE(SUM(length(payload)), 0)
                FROM provider_cache
                GROUP BY provider;
                """;
            await using var providerReader = await providerCommand
                .ExecuteReaderAsync(ct)
                .ConfigureAwait(false);
            while (await providerReader.ReadAsync(ct).ConfigureAwait(false))
            {
                providers[providerReader.GetString(0)] =
                    new MetadataCacheProviderStatistics(
                        providerReader.GetInt64(1),
                        providerReader.GetInt64(2));
            }

            return new MetadataCacheStatistics(
                count,
                bytes,
                oldest,
                newest,
                "sqlite",
                providers);
        }
        catch (Exception ex) when (IsSqliteAccessFailure(ex))
        {
            _logger.LogWarning(ex, "Unable to read SQLite metadata cache statistics at {Path}.", _databasePath);
            return new MetadataCacheStatistics(0, 0, null, null, "sqlite-unavailable");
        }
    }

    /// <inheritdoc />
    public void Dispose() =>
        SqliteConnection.ClearAllPools();

    private async Task<CacheReadResult<T>> TryReadAsync<T>(
        MetadataCacheKey key,
        JsonTypeInfo<T> valueTypeInfo,
        Func<T, bool> isCacheable,
        CancellationToken ct)
    {
        try
        {
            await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT payload, expires_utc
                FROM provider_cache
                WHERE cache_key = $key
                  AND provider = $provider
                  AND operation = $operation
                  AND schema_version = $schemaVersion
                """;
            command.Parameters.AddWithValue("$key", key.GetStorageKey());
            command.Parameters.AddWithValue("$provider", key.Provider);
            command.Parameters.AddWithValue("$operation", key.Operation);
            command.Parameters.AddWithValue("$schemaVersion", GetEntrySchemaVersion(key));
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                return CacheReadResult<T>.Miss;

            var expires = reader.GetInt64(1);
            var now = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
            if (expires <= now)
            {
                await DeleteAsync(key, ct).ConfigureAwait(false);
                return CacheReadResult<T>.Miss;
            }

            var compressed = (byte[])reader["payload"];
            await using var compressedStream = new MemoryStream(compressed, writable: false);
            await using var gzip = new GZipStream(compressedStream, CompressionMode.Decompress);
            var value = await JsonSerializer
                .DeserializeAsync(gzip, valueTypeInfo, ct)
                .ConfigureAwait(false);
            if (value is null || !isCacheable(value))
            {
                await DeleteAsync(key, ct).ConfigureAwait(false);
                return CacheReadResult<T>.Miss;
            }

            return new CacheReadResult<T>(
                true,
                value,
                TimeSpan.FromSeconds(expires - now));
        }
        catch (Exception ex) when (
            ex is JsonException or InvalidDataException or IOException or NotSupportedException or SqliteException)
        {
            _logger.LogWarning(
                ex,
                "Ignoring corrupt or unreadable SQLite metadata cache entry for provider {Provider} operation {Operation}.",
                key.Provider,
                key.Operation);
            try
            {
                await DeleteAsync(key, ct).ConfigureAwait(false);
            }
            catch (Exception deleteEx) when (IsSqliteAccessFailure(deleteEx))
            {
                _logger.LogWarning(deleteEx, "Unable to remove corrupt SQLite cache entry.");
            }
            return CacheReadResult<T>.Miss;
        }
    }

    private async Task<bool> TryWriteAsync<T>(
        MetadataCacheKey key,
        T value,
        JsonTypeInfo<T> valueTypeInfo,
        TimeSpan ttl,
        CancellationToken ct)
    {
        try
        {
            await using var payloadStream = new MemoryStream();
            await using (var gzip = new GZipStream(
                payloadStream,
                CompressionLevel.SmallestSize,
                leaveOpen: true))
            {
                await JsonSerializer.SerializeAsync(gzip, value, valueTypeInfo, ct).ConfigureAwait(false);
            }

            var now = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
            var expires = _timeProvider.GetUtcNow().Add(ttl).ToUnixTimeSeconds();
            await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO provider_cache
                    (cache_key, provider, operation, schema_version, payload, created_utc, expires_utc)
                VALUES
                    ($key, $provider, $operation, $schemaVersion, $payload, $created, $expires)
                ON CONFLICT(cache_key) DO UPDATE SET
                    provider = excluded.provider,
                    operation = excluded.operation,
                    schema_version = excluded.schema_version,
                    payload = excluded.payload,
                    created_utc = excluded.created_utc,
                    expires_utc = excluded.expires_utc;
                """;
            command.Parameters.AddWithValue("$key", key.GetStorageKey());
            command.Parameters.AddWithValue("$provider", key.Provider);
            command.Parameters.AddWithValue("$operation", key.Operation);
            command.Parameters.AddWithValue("$schemaVersion", GetEntrySchemaVersion(key));
            command.Parameters.AddWithValue("$payload", payloadStream.ToArray());
            command.Parameters.AddWithValue("$created", now);
            command.Parameters.AddWithValue("$expires", expires);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (IsSqliteAccessFailure(ex))
        {
            _logger.LogWarning(
                ex,
                "Unable to persist SQLite metadata cache entry for provider {Provider} operation {Operation}.",
                key.Provider,
                key.Operation);
            return false;
        }
    }

    private async Task DeleteAsync(
        MetadataCacheKey key,
        CancellationToken ct)
    {
        if (!await EnsureInitializedAsync(ct).ConfigureAwait(false))
            return;

        await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM provider_cache WHERE cache_key = $key;";
        command.Parameters.AddWithValue("$key", key.GetStorageKey());
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<bool> EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized)
            return _available;

        await _initializationLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized)
                return _available;

            try
            {
                Directory.CreateDirectory(_cacheRoot);
                await using var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
                var version = await ReadSchemaVersionAsync(connection, ct).ConfigureAwait(false);
                if (version > CurrentSchemaVersion)
                {
                    _available = false;
                    _initialized = true;
                    _logger.LogWarning(
                        "SQLite metadata cache schema version {Version} is newer than supported version {Supported}. " +
                        "The database will remain untouched; using memory and providers.",
                        version,
                        CurrentSchemaVersion);
                    return false;
                }

                await ConfigureJournalModeAsync(connection, ct).ConfigureAwait(false);
                await CreateSchemaAsync(connection, ct).ConfigureAwait(false);
                await PurgeExpiredAsync(connection, ct).ConfigureAwait(false);
                await CleanupLegacyFilesAsync(ct).ConfigureAwait(false);
                _available = true;
                _initialized = true;
                return true;
            }
            catch (Exception ex) when (IsSqliteAccessFailure(ex))
            {
                _available = false;
                _initialized = true;
                _logger.LogWarning(
                    ex,
                    "SQLite metadata cache is unavailable at {Path}; using memory and providers.",
                    _databasePath);
                return false;
            }
        }
        finally
        {
            _initializationLock.Release();
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                DefaultTimeout = 5,
                Pooling = true
            }.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await ConfigureConnectionAsync(connection, ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task ConfigureConnectionAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using var configure = connection.CreateCommand();
        configure.CommandText =
            "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        await configure.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ConfigureJournalModeAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using var configure = connection.CreateCommand();
        configure.CommandText = "PRAGMA journal_mode=WAL;";
        await configure.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<long> ReadSchemaVersionAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using var table = connection.CreateCommand();
        table.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_info';";
        var count = (long)(await table.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (count == 0)
            return 0;

        await using var version = connection.CreateCommand();
        version.CommandText = "SELECT MAX(version) FROM schema_info;";
        var value = await version.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static async Task CreateSchemaAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS schema_info(version INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS provider_cache(
                cache_key TEXT PRIMARY KEY,
                provider TEXT NOT NULL,
                operation TEXT NOT NULL,
                schema_version INTEGER NOT NULL,
                payload BLOB NOT NULL,
                created_utc INTEGER NOT NULL,
                expires_utc INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_provider_cache_expires
                ON provider_cache(expires_utc);
            CREATE INDEX IF NOT EXISTS ix_provider_cache_provider
                ON provider_cache(provider);
            INSERT INTO schema_info(version)
            SELECT 1
            WHERE NOT EXISTS (SELECT 1 FROM schema_info);
            """;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task PurgeExpiredAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM provider_cache WHERE expires_utc <= $now;";
        command.Parameters.AddWithValue(
            "$now",
            _timeProvider.GetUtcNow().ToUnixTimeSeconds());
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task CleanupLegacyFilesAsync(CancellationToken ct)
    {
        var legacy = Path.Combine(_cacheRoot, "metadata-v1");
        if (File.Exists(legacy))
            throw new IOException(
                $"Legacy cache path '{legacy}' is a file and cannot be safely cleared.");
        if (!Directory.Exists(legacy))
            return;

        foreach (var file in Directory.EnumerateFiles(legacy))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (MetadataCacheKey.IsOwnedEntryFileName(name) ||
                name is "generation.txt" or "generation.lock" or "clear.lock" or "purge.pending" ||
                name.EndsWith(".lock", StringComparison.Ordinal) ||
                name.EndsWith(".tmp", StringComparison.Ordinal))
            {
                File.Delete(file);
            }
        }

        if (!Directory.EnumerateFileSystemEntries(legacy).Any())
            Directory.Delete(legacy);
    }

    private static int GetEntrySchemaVersion(MetadataCacheKey key) =>
        int.TryParse(
            key.SchemaVersion,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var version)
            ? version
            : throw new ArgumentException(
                $"Cache schema version '{key.SchemaVersion}' is not an integer.",
                nameof(key));

    private SemaphoreSlim GetEntryLock(string key) =>
        _entryLocks[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)_entryLocks.Length];

    private static bool IsSqliteAccessFailure(Exception exception) =>
        exception is SqliteException or IOException or UnauthorizedAccessException or ArgumentException;

    private sealed record CacheReadResult<T>(bool Found, T Value, TimeSpan RemainingTtl = default)
    {
        public static CacheReadResult<T> Miss => new(false, default!);
    }
}
