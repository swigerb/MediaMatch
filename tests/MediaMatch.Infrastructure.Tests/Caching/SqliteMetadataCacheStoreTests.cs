using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace MediaMatch.Infrastructure.Tests.Caching;

public sealed class SqliteMetadataCacheStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            nameof(SqliteMetadataCacheStoreTests),
            Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task GetOrCreateAsync_SecondStore_ReusesCompressedEntryWithoutFactory()
    {
        var key = CreateKey("persisted");
        using var firstMemory = new MemoryCache(new MemoryCacheOptions());
        var first = CreateCache(firstMemory);
        await first.GetOrCreateAsync(
            key,
            _ => Task.FromResult("original"),
            ttl: TimeSpan.FromHours(1));

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var factoryCalls = 0;
        var result = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ =>
            {
                factoryCalls++;
                return Task.FromResult("replacement");
            });

        result.Should().Be("original");
        factoryCalls.Should().Be(0);
        var dbLength = new FileInfo(GetDatabasePath()).Length;
        dbLength.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task GetOrCreateAsync_CorruptCompressedPayload_TreatsAsMiss()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCache(memory);
        var key = CreateKey("corrupt");
        await cache.GetOrCreateAsync(key, _ => Task.FromResult("original"));

        await using (var connection = OpenDatabase())
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE provider_cache SET payload = $payload WHERE cache_key = $key;";
            command.Parameters.AddWithValue("$payload", new byte[] { 0, 1, 2 });
            command.Parameters.AddWithValue("$key", key.GetStorageKey());
            await command.ExecuteNonQueryAsync();
        }

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var result = await CreateCache(secondMemory).GetOrCreateAsync(
            key,
            _ => Task.FromResult("fresh"));

        result.Should().Be("fresh");
    }

    [Fact]
    public async Task GetOrCreateAsync_ConcurrentWriters_PersistsAllEntries()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var store = new SqliteMetadataCacheStore(_directory);
        var cache = new MetadataCache(memory, store: store);

        await Task.WhenAll(
            Enumerable.Range(0, 32).Select(async index =>
            {
                var key = CreateKey($"writer-{index}");
                var value = await cache.GetOrCreateAsync(
                    key,
                    _ => Task.FromResult($"value-{index}"));
                value.Should().Be($"value-{index}");
            }));

        var statistics = await store.GetStatisticsAsync();
        statistics.EntryCount.Should().Be(32);
        statistics.TotalBytes.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ClearAsync_AndStatistics_OperateOnSqliteEntries()
    {
        var store = new SqliteMetadataCacheStore(_directory);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory, store: store);
        await cache.GetOrCreateAsync(CreateKey("one"), _ => Task.FromResult("one"));
        await cache.GetOrCreateAsync(CreateKey("two"), _ => Task.FromResult("two"));

        var before = await cache.GetStatisticsAsync();
        before.EntryCount.Should().Be(2);
        before.OldestEntryUtc.Should().NotBeNull();
        before.NewestEntryUtc.Should().NotBeNull();

        (await cache.ClearAsync()).Should().BeTrue();
        (await cache.GetStatisticsAsync()).EntryCount.Should().Be(0);
    }

    [Fact]
    public async Task EnsureSchema_UnversionedDatabase_MigratesToCurrentSchema()
    {
        Directory.CreateDirectory(_directory);
        await using (var connection = OpenDatabase())
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE schema_info(version INTEGER NOT NULL);";
            await command.ExecuteNonQueryAsync();
        }

        var store = new SqliteMetadataCacheStore(_directory);
        (await store.ValidateAsync()).Should().BeTrue();

        await using var verify = OpenDatabase();
        await using var version = verify.CreateCommand();
        version.CommandText = "SELECT MAX(version) FROM schema_info;";
        Convert.ToInt32(await version.ExecuteScalarAsync())
            .Should().Be(1);
        await using var table = verify.CreateCommand();
        table.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE name = 'provider_cache';";
        Convert.ToInt32(await table.ExecuteScalarAsync())
            .Should().Be(1);
    }

    [Fact]
    public async Task EnsureSchema_NewerVersion_LeavesDatabaseAndLegacyEntriesUntouched()
    {
        Directory.CreateDirectory(_directory);
        await using (var connection = OpenDatabase())
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE schema_info(version INTEGER NOT NULL);
                INSERT INTO schema_info(version) VALUES (999);
                CREATE TABLE sentinel(value TEXT);
                INSERT INTO sentinel(value) VALUES ('unchanged');
                """;
            await command.ExecuteNonQueryAsync();
        }

        var legacy = Path.Combine(_directory, "metadata-v1");
        Directory.CreateDirectory(legacy);
        var legacyPath = Path.Combine(
            legacy,
            new MetadataCacheKey("tmdb", "movie", "legacy", "en", "1").GetFileName());
        await File.WriteAllTextAsync(legacyPath, "legacy");
        var store = new SqliteMetadataCacheStore(_directory);

        (await store.ValidateAsync()).Should().BeFalse();
        File.Exists(legacyPath).Should().BeTrue();
        await using var verify = OpenDatabase();
        await using var sentinel = verify.CreateCommand();
        sentinel.CommandText = "SELECT value FROM sentinel;";
        (await sentinel.ExecuteScalarAsync()).Should().Be("unchanged");
    }

    [Fact]
    public async Task BundledSqlite_Fts5_IsAvailable()
    {
        Directory.CreateDirectory(_directory);
        await using var connection = OpenDatabase();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE VIRTUAL TABLE test_fts USING fts5(content);
            INSERT INTO test_fts(content) VALUES ('deterministic offline search');
            SELECT COUNT(*) FROM test_fts WHERE test_fts MATCH 'offline';
            """;

        Convert.ToInt32(await command.ExecuteScalarAsync()).Should().Be(1);
    }

    [Fact]
    public async Task TvMazeSeason_ConcurrentColdAndWarmRuns_UsesTwoThenZeroRequests()
    {
        var handler = new TvMazeBatchHandler();
        var cache = CreateCache(
            new MemoryCache(new MemoryCacheOptions()),
            new SqliteMetadataCacheStore(_directory));
        var provider = CreateProvider(handler, cache);

        var cold = Enumerable.Range(1, 24)
            .Select(async _ =>
            {
                var search = await provider.SearchAsync("Batch Show");
                return await provider.GetEpisodesAsync(search.Single());
            });
        (await Task.WhenAll(cold))
            .Should()
            .OnlyContain(episodes => episodes.Count == 24);
        handler.RequestCount.Should().BeLessThanOrEqualTo(2);

        using var secondMemory = new MemoryCache(new MemoryCacheOptions());
        var secondCache = CreateCache(
            secondMemory,
            new SqliteMetadataCacheStore(_directory));
        var second = CreateProvider(handler, secondCache);
        var warmSearch = await second.SearchAsync("Batch Show");
        (await second.GetEpisodesAsync(warmSearch.Single())).Should().HaveCount(24);
        handler.RequestCount.Should().BeLessThanOrEqualTo(2);
        var persistedStatistics = await secondCache.GetStatisticsAsync();

        using (secondCache.BeginBypassScope())
        {
            var bypassedSearch = await second.SearchAsync("Batch Show");
            (await second.GetEpisodesAsync(bypassedSearch.Single()))
                .Should().HaveCount(24);
        }

        handler.RequestCount.Should().Be(4);
        var afterBypass = await secondCache.GetStatisticsAsync();
        afterBypass.EntryCount.Should().Be(persistedStatistics.EntryCount);
        afterBypass.OldestEntryUtc.Should().Be(persistedStatistics.OldestEntryUtc);
        afterBypass.NewestEntryUtc.Should().Be(persistedStatistics.NewestEntryUtc);
    }

    [Theory]
    [InlineData("Running", 24)]
    [InlineData("Ended", 720)]
    public async Task TvMazeEpisodeList_SeriesStatus_PersistsStatusAwareExpiry(
        string status,
        int expectedHours)
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var store = new SqliteMetadataCacheStore(_directory, time);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory, timeProvider: time, store: store);
        var provider = CreateProvider(
            new TvMazeStatusHandler(status),
            cache);
        var search = await provider.SearchAsync("Status Show");

        await provider.GetEpisodesAsync(search.Single());

        await using var connection = OpenDatabase();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT expires_utc
            FROM provider_cache
            WHERE operation = 'episodes';
            """;
        var expires = Convert.ToInt64(await command.ExecuteScalarAsync());
        expires.Should().Be(
            now.AddHours(expectedHours).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task TvdbEpisodeList_ContinuingStatus_PersistsTwentyFourHourExpiry()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var store = new SqliteMetadataCacheStore(_directory, time);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory, timeProvider: time, store: store);
        var provider = CreateTvdbProvider(
            new TvdbStatusHandler("Continuing"),
            cache);
        var search = await provider.SearchAsync("Status Show");

        await provider.GetEpisodesAsync(search.Single());

        await using var connection = OpenDatabase();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT expires_utc
            FROM provider_cache
            WHERE operation = 'episodes';
            """;
        var expires = Convert.ToInt64(await command.ExecuteScalarAsync());
        expires.Should().Be(now.AddHours(24).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task GetOrCreateAsync_RequestBeyondMaximum_PersistsCappedExpiry()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var store = new SqliteMetadataCacheStore(_directory, time);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory, timeProvider: time, store: store);

        await cache.GetOrCreateAsync(
            CreateKey("ceiling"),
            _ => Task.FromResult("value"),
            ttl: TimeSpan.FromDays(365));

        await using var connection = OpenDatabase();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT expires_utc FROM provider_cache;";
        var expires = Convert.ToInt64(await command.ExecuteScalarAsync());
        expires.Should().Be(
            now.Add(MetadataCachePolicy.MaximumTtl).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task EnsureInitialized_ExpiredRow_PurgesIt()
    {
        var store = new SqliteMetadataCacheStore(_directory);
        (await store.ValidateAsync()).Should().BeTrue();
        await using (var connection = OpenDatabase())
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO provider_cache
                    (cache_key, provider, operation, schema_version, payload, created_utc, expires_utc)
                VALUES
                    ('expired', 'test', 'test', 1, X'00', 0, 0);
                """;
            await command.ExecuteNonQueryAsync();
        }

        var reopened = new SqliteMetadataCacheStore(_directory);
        (await reopened.ValidateAsync()).Should().BeTrue();
        (await reopened.GetStatisticsAsync()).EntryCount.Should().Be(0);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 3 && Directory.Exists(_directory); attempt++)
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(25);
            }
        }
    }

    private MetadataCache CreateCache(
        IMemoryCache memory,
        SqliteMetadataCacheStore? store = null) =>
        new(memory, store: store ?? new SqliteMetadataCacheStore(_directory));

    private static TvMazeEpisodeProvider CreateProvider(
        HttpMessageHandler handler,
        MetadataCache cache) =>
        new(
            new MediaMatchHttpClient(
                new HttpClient(handler),
                NullLogger<MediaMatchHttpClient>.Instance,
                maxRetries: 0),
            cache,
            new ApiConfiguration
            {
                TvMazeBaseUrl = "https://api.tvmaze.test",
                CacheTtlMinutes = 60
            },
            NullLogger<TvMazeEpisodeProvider>.Instance);

    private SqliteConnection OpenDatabase()
    {
        var connection = new SqliteConnection(
            $"Data Source={GetDatabasePath()};Pooling=False");
        connection.Open();
        return connection;
    }

    private static MetadataCacheKey CreateKey(string identity) =>
        new("tvmaze", "episodes", identity, "none", "1");

    private string GetDatabasePath() => Path.Combine(_directory, "metadata.db");

    private static TvdbEpisodeProvider CreateTvdbProvider(
        HttpMessageHandler handler,
        MetadataCache cache) =>
        new(
            new MediaMatchHttpClient(
                new HttpClient(handler),
                NullLogger<MediaMatchHttpClient>.Instance,
                maxRetries: 0),
            cache,
            new ApiConfiguration
            {
                TvdbApiKey = "tvdb-test-key",
                TvdbBaseUrl = "https://api.tvdb.test/v4",
                CacheTtlMinutes = 60
            },
            NullLogger<TvdbEpisodeProvider>.Instance);

    private sealed class TvMazeBatchHandler : HttpMessageHandler
    {
        public int RequestCount;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref RequestCount);
            string content;
            if (request.RequestUri!.PathAndQuery.StartsWith(
                "/search/shows",
                StringComparison.Ordinal))
            {
                content =
                    """[{"score":1,"show":{"id":42,"name":"Batch Show","status":"Ended"}}]""";
            }
            else
            {
                var episodes = Enumerable.Range(1, 24)
                    .Select(index =>
                        $$"""{"id":{{index}},"season":1,"number":{{index}},"name":"Episode {{index}}"}""");
                content = $"[{string.Join(',', episodes)}]";
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class TvdbStatusHandler(string status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var content = path.Contains("/login", StringComparison.Ordinal)
                ? """{"status":"success","data":{"token":"fake-token"}}"""
                : path.Contains("/search", StringComparison.Ordinal)
                    ? $$"""{"status":"success","data":[{"tvdb_id":"7","name":"Status Show","status":"{{status}}"}]}"""
                    : """{"status":"success","data":{"episodes":[{"seasonNumber":1,"number":1,"name":"Pilot","aired":"2026-01-01"}]}}""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class TvMazeStatusHandler(string status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = request.RequestUri!.PathAndQuery.StartsWith(
                "/search/shows",
                StringComparison.Ordinal)
                ? "[{\"score\":1,\"show\":{\"id\":7,\"name\":\"Status Show\",\"status\":\"" +
                    status + "\"}}]"
                : """[{"id":1,"season":1,"number":1,"name":"Pilot"}]""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
        }
    }
}
