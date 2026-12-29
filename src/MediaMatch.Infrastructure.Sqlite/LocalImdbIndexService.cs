using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Sqlite;

/// <summary>Builds and queries the profile-local IMDb non-commercial dataset index.</summary>
public sealed class LocalImdbIndexService : ILocalImdbIndexService, IDisposable
{
    public const string DatasetUrl =
        "https://datasets.imdbws.com/title.basics.tsv.gz";

    public const int CurrentSchemaVersion = 1;

    private const string DatasetSource = "IMDb";
    private const int ProgressInterval = 5_000;
    private static readonly HashSet<string> MovieTypes =
        ["movie", "tvMovie"];
    private static readonly HashSet<string> TvTypes =
        ["tvSeries", "tvMiniSeries"];
    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LocalImdbIndexService> _logger;
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly string _indexRoot;
    private SqliteConnection? _readConnection;
    private SqliteCommand? _exactWithYearCommand;
    private SqliteCommand? _exactWithoutYearCommand;
    private SqliteCommand? _ftsCommand;
    private SqliteCommand? _lookupCommand;

    /// <summary>Initializes an index service against a profile-specific storage root.</summary>
    public LocalImdbIndexService(
        HttpClient httpClient,
        string? profileDirectory = null,
        TimeProvider? timeProvider = null,
        ILogger<LocalImdbIndexService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _indexRoot = profileDirectory is null
            ? new MediaMatchPaths().IndexDirectory
            : Path.Combine(profileDirectory, "index");
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<LocalImdbIndexService>.Instance;
    }

    /// <inheritdoc />
    public bool IsInstalled => File.Exists(DatabasePath);

    internal long MaxDownloadBytes { get; init; } = HttpResponseLimits.ImdbDownload;

    internal long MaxContentBytes { get; init; } = HttpResponseLimits.ImdbContent;

    internal string DatabasePath => Path.Combine(_indexRoot, "imdb.db");

    internal string TemporaryDatabasePath =>
        Path.Combine(_indexRoot, "imdb.db.tmp");

    /// <inheritdoc />
    public async Task<LocalImdbIndexStatus> GetStatusAsync(
        CancellationToken ct = default)
    {
        await _readLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await GetStatusCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _readLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<LocalImdbIndexStatus> UpdateAsync(
        LocalImdbIndexOptions options,
        bool acceptTerms,
        IProgress<LocalImdbIndexProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!acceptTerms)
            throw new LocalImdbTermsNotAcceptedException();

        await _updateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_indexRoot);
            DeleteTemporaryFiles();
            progress?.Report(new(
                "Downloading",
                0,
                null,
                "Downloading IMDb title dataset..."));

            using var request = new HttpRequestMessage(HttpMethod.Get, DatasetUrl);
            using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxDownloadBytes)
                throw HttpResponseLimits.CreateException(DatasetSource, MaxDownloadBytes);
            await using var responseStream = await response.Content
                .ReadAsStreamAsync(ct)
                .ConfigureAwait(false);
            await using var limitedStream = new LimitedReadStream(
                responseStream,
                DatasetSource,
                MaxDownloadBytes);
            await using var downloadStream = new ProgressReadStream(
                limitedStream,
                response.Content.Headers.ContentLength,
                bytes => ReportDownloadProgress(progress, bytes));

            var rowCount = await BuildDatabaseAsync(
                    downloadStream,
                    options,
                    response.Content.Headers.LastModified,
                    progress,
                    ct)
                .ConfigureAwait(false);
            Report(
                progress,
                "Finalizing",
                rowCount,
                rowCount,
                "Finalizing index...");
            await _readLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await CloseReadConnectionAsync().ConfigureAwait(false);
                SqliteConnection.ClearAllPools();
                File.Move(TemporaryDatabasePath, DatabasePath, overwrite: true);
            }
            finally
            {
                _readLock.Release();
            }

            var status = await GetStatusAsync(CancellationToken.None)
                .ConfigureAwait(false);
            progress?.Report(new(
                "Complete",
                status.TitleCount,
                status.TitleCount,
                $"Installed {status.TitleCount:N0} titles."));
            return status;
        }
        catch
        {
            SqliteConnection.ClearAllPools();
            DeleteTemporaryFiles();
            throw;
        }
        finally
        {
            _updateLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task RemoveAsync(CancellationToken ct = default)
    {
        await _updateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            await _readLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await CloseReadConnectionAsync().ConfigureAwait(false);
                SqliteConnection.ClearAllPools();
                DeleteIfExists(DatabasePath);
                DeleteIfExists(DatabasePath + "-journal");
                DeleteIfExists(DatabasePath + "-wal");
                DeleteIfExists(DatabasePath + "-shm");
                DeleteTemporaryFiles();
            }
            finally
            {
                _readLock.Release();
            }
        }
        finally
        {
            _updateLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LocalImdbTitle>> SearchAsync(
        string title,
        int? year,
        int limit = 10,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        await _readLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsInstalled)
                return [];

            await GetReadConnectionAsync(ct).ConfigureAwait(false);
            var normalized = NormalizeTitle(title);
            var exact = year.HasValue
                ? _exactWithYearCommand!
                : _exactWithoutYearCommand!;
            exact.Parameters["$title"].Value = normalized;
            if (year.HasValue)
                exact.Parameters["$year"].Value = year.Value;
            exact.Parameters["$limit"].Value = limit;
            var exactResults = ReadTitles(exact, ct);
            if (exactResults.Count > 0)
                return exactResults;

            var match = CreateFtsQuery(title);
            if (match.Length == 0)
                return [];

            var fts = _ftsCommand!;
            fts.Parameters["$match"].Value = match;
            fts.Parameters["$year"].Value = year.HasValue ? year.Value : DBNull.Value;
            fts.Parameters["$limit"].Value = limit;
            return ReadTitles(fts, ct);
        }
        finally
        {
            _readLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<LocalImdbTitle?> LookupAsync(
        string imdbId,
        CancellationToken ct = default)
    {
        await _readLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (string.IsNullOrWhiteSpace(imdbId) || !IsInstalled)
                return null;

            var normalized = imdbId.Trim();
            if (!IsImdbId(normalized))
                return null;

            await GetReadConnectionAsync(ct).ConfigureAwait(false);
            var command = _lookupCommand!;
            command.Parameters["$id"].Value = normalized;
            var results = ReadTitles(command, ct);
            return results.FirstOrDefault();
        }
        finally
        {
            _readLock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _exactWithYearCommand?.Dispose();
        _exactWithoutYearCommand?.Dispose();
        _ftsCommand?.Dispose();
        _lookupCommand?.Dispose();
        _readConnection?.Dispose();
        _readLock.Dispose();
        _updateLock.Dispose();
    }

    private async Task<long> BuildDatabaseAsync(
        Stream compressedStream,
        LocalImdbIndexOptions options,
        DateTimeOffset? lastModified,
        IProgress<LocalImdbIndexProgress>? progress,
        CancellationToken ct)
    {
        await using var gzip = new GZipStream(
            compressedStream,
            CompressionMode.Decompress,
            leaveOpen: true);
        await using var content = new LimitedReadStream(
            gzip,
            DatasetSource,
            MaxContentBytes,
            HttpResponseLimits.ImdbLine);
        using var reader = new StreamReader(
            content,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 8 * 1024,
            leaveOpen: true);

        await using var connection = OpenWriteConnection();
        await CreateSchemaAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(ct)
            .ConfigureAwait(false);
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            """
            INSERT INTO titles
                (tconst, title_type, primary_title, original_title, start_year,
                 runtime_minutes, norm_title)
            VALUES
                ($id, $type, $primary, $original, $year, $runtime, $norm);
            """;
        var id = insert.Parameters.Add("$id", SqliteType.Text);
        var titleType = insert.Parameters.Add("$type", SqliteType.Text);
        var primary = insert.Parameters.Add("$primary", SqliteType.Text);
        var original = insert.Parameters.Add("$original", SqliteType.Text);
        var year = insert.Parameters.Add("$year", SqliteType.Integer);
        var runtime = insert.Parameters.Add("$runtime", SqliteType.Integer);
        var norm = insert.Parameters.Add("$norm", SqliteType.Text);

        var header = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        var columns = ParseColumns(header);
        long indexed = 0;
        long accepted = 0;
        long skipped = 0;
        Report(progress, "Indexing", 0, null, "Indexing titles...");
        string? line;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
        {
            ct.ThrowIfCancellationRequested();
            if (TryReadTitle(
                    line,
                    columns,
                    options,
                    out var title,
                    out var titleYear,
                    out var titleRuntime))
            {
                id.Value = title.ImdbId;
                titleType.Value = title.TitleType;
                primary.Value = title.PrimaryTitle;
                original.Value = title.OriginalTitle;
                year.Value = titleYear.HasValue ? titleYear.Value : DBNull.Value;
                runtime.Value = titleRuntime.HasValue ? titleRuntime.Value : DBNull.Value;
                norm.Value = NormalizeTitle(title.PrimaryTitle);
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                accepted++;
                if (accepted % ProgressInterval == 0)
                {
                    Report(
                        progress,
                        "Indexing",
                        accepted,
                        null,
                        $"Indexing {accepted:N0} titles...");
                }
            }
            else
            {
                skipped++;
            }
            indexed++;
        }

        await using (var finalization = connection.CreateCommand())
        {
            finalization.Transaction = transaction;
            finalization.CommandText =
                """
                INSERT INTO index_info
                    (schema_version, source_url, last_modified, downloaded_utc,
                     title_count, skipped_count, include_tv, include_adult)
                VALUES
                    ($schema, $url, $modified, $downloaded, $count, $skipped,
                     $includeTv, $includeAdult);
                """;
            finalization.Parameters.AddWithValue("$schema", CurrentSchemaVersion);
            finalization.Parameters.AddWithValue("$url", DatasetUrl);
            finalization.Parameters.AddWithValue(
                "$modified",
                lastModified?.ToString("O", CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
            finalization.Parameters.AddWithValue(
                "$downloaded",
                _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
            finalization.Parameters.AddWithValue("$count", accepted);
            finalization.Parameters.AddWithValue("$skipped", skipped);
            finalization.Parameters.AddWithValue("$includeTv", options.IncludeTv ? 1 : 0);
            finalization.Parameters.AddWithValue("$includeAdult", options.IncludeAdult ? 1 : 0);
            await finalization.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        Report(progress, "Finalizing", accepted, accepted, "Rebuilding search index...");
        await using (var rebuild = connection.CreateCommand())
        {
            rebuild.CommandText =
                """
                INSERT INTO titles_fts(titles_fts) VALUES('rebuild');
                INSERT INTO titles_fts(titles_fts) VALUES('optimize');
                """;
            await rebuild.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using (var integrity = connection.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            var result = Convert.ToString(
                await integrity.ExecuteScalarAsync(ct).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (!string.Equals(result, "ok", StringComparison.Ordinal))
                throw new InvalidDataException($"IMDb index integrity check failed: {result}");
        }

        _logger.LogInformation(
            "Built IMDb local index with {Accepted} accepted titles from {Read} rows.",
            accepted,
            indexed);
        return accepted;
    }

    private async Task<LocalImdbIndexStatus> GetStatusCoreAsync(
        CancellationToken ct)
    {
        if (!IsInstalled)
            return new(false, 0, null, 0, false, false);

        var file = new FileInfo(DatabasePath);
        var connection = await GetReadConnectionAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT schema_version, downloaded_utc, title_count, include_tv, include_adult
            FROM index_info
            ORDER BY rowid DESC
            LIMIT 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                "The local IMDb index is missing required index information.");
        }

        var schemaVersion = reader.GetInt32(0);
        if (schemaVersion > CurrentSchemaVersion)
        {
            throw new NotSupportedException(
                $"Local IMDb index schema {schemaVersion} is newer than supported schema {CurrentSchemaVersion}.");
        }
        var downloaded = reader.IsDBNull(1)
            ? (DateTimeOffset?)null
            : DateTimeOffset.Parse(
                reader.GetString(1),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind);
        return new(
            true,
            reader.GetInt64(2),
            downloaded,
            file.Length,
            reader.GetInt64(3) != 0,
            reader.GetInt64(4) != 0,
            schemaVersion);
    }

    private async Task<SqliteConnection> GetReadConnectionAsync(CancellationToken ct)
    {
        if (_readConnection is not null)
            return _readConnection;

        var connection = CreateConnection(SqliteOpenMode.ReadOnly);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            PrepareReadCommands(connection);
            _readConnection = connection;
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private SqliteConnection OpenWriteConnection()
    {
        var connection = CreateConnection(SqliteOpenMode.ReadWriteCreate);
        connection.Open();
        return connection;
    }

    private SqliteConnection CreateConnection(SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = mode == SqliteOpenMode.ReadOnly
                ? DatabasePath
                : TemporaryDatabasePath,
            Mode = mode,
            DefaultTimeout = 5,
            Pooling = false,
            Cache = SqliteCacheMode.Private
        }.ToString());

    private async Task CloseReadConnectionAsync()
    {
        if (_readConnection is null)
            return;
        if (_exactWithYearCommand is not null)
            await _exactWithYearCommand.DisposeAsync().ConfigureAwait(false);
        if (_exactWithoutYearCommand is not null)
            await _exactWithoutYearCommand.DisposeAsync().ConfigureAwait(false);
        if (_ftsCommand is not null)
            await _ftsCommand.DisposeAsync().ConfigureAwait(false);
        if (_lookupCommand is not null)
            await _lookupCommand.DisposeAsync().ConfigureAwait(false);
        await _readConnection.DisposeAsync().ConfigureAwait(false);
        _exactWithYearCommand = null;
        _exactWithoutYearCommand = null;
        _ftsCommand = null;
        _lookupCommand = null;
        _readConnection = null;
    }

    private void PrepareReadCommands(SqliteConnection connection)
    {
        _exactWithYearCommand = CreatePreparedCommand(
            connection,
            """
            SELECT tconst, title_type, primary_title, original_title, start_year, runtime_minutes
            FROM titles
            WHERE norm_title = $title AND start_year = $year
            ORDER BY CASE title_type WHEN 'movie' THEN 0 WHEN 'tvMovie' THEN 1 ELSE 2 END, rowid
            LIMIT $limit;
            """,
            "$title", "$year", "$limit");
        _exactWithoutYearCommand = CreatePreparedCommand(
            connection,
            """
            SELECT tconst, title_type, primary_title, original_title, start_year, runtime_minutes
            FROM titles
            WHERE norm_title = $title
            ORDER BY CASE title_type WHEN 'movie' THEN 0 WHEN 'tvMovie' THEN 1 ELSE 2 END, rowid
            LIMIT $limit;
            """,
            "$title", "$limit");
        _ftsCommand = CreatePreparedCommand(
            connection,
            """
            SELECT t.tconst, t.title_type, t.primary_title, t.original_title,
                   t.start_year, t.runtime_minutes
            FROM titles_fts
            JOIN titles AS t ON t.rowid = titles_fts.rowid
            WHERE titles_fts MATCH $match
            ORDER BY bm25(titles_fts),
                     CASE WHEN $year IS NULL THEN 0 ELSE
                         ABS(COALESCE(t.start_year, $year) - $year)
                     END,
                     t.rowid
            LIMIT $limit;
            """,
            "$match", "$year", "$limit");
        _lookupCommand = CreatePreparedCommand(
            connection,
            """
            SELECT tconst, title_type, primary_title, original_title, start_year, runtime_minutes
            FROM titles
            WHERE tconst = $id
            LIMIT 1;
            """,
            "$id");
    }

    private static SqliteCommand CreatePreparedCommand(
        SqliteConnection connection,
        string commandText,
        params string[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = commandText;
        foreach (var parameter in parameters)
            command.Parameters.AddWithValue(parameter, DBNull.Value);
        command.Prepare();
        return command;
    }

    private static async Task CreateSchemaAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA journal_mode=OFF;
            PRAGMA synchronous=OFF;
            PRAGMA temp_store=MEMORY;
            CREATE TABLE titles (
                rowid INTEGER PRIMARY KEY,
                tconst TEXT UNIQUE NOT NULL,
                title_type TEXT NOT NULL,
                primary_title TEXT NOT NULL,
                original_title TEXT NOT NULL,
                start_year INTEGER,
                runtime_minutes INTEGER,
                norm_title TEXT NOT NULL
            );
            CREATE INDEX titles_norm_year
                ON titles(norm_title, start_year);
            CREATE VIRTUAL TABLE titles_fts USING fts5(
                primary_title,
                original_title,
                content='titles',
                content_rowid='rowid',
                tokenize='unicode61 remove_diacritics 2');
            CREATE TABLE index_info (
                rowid INTEGER PRIMARY KEY,
                schema_version INTEGER NOT NULL,
                source_url TEXT NOT NULL,
                last_modified TEXT,
                downloaded_utc TEXT NOT NULL,
                title_count INTEGER NOT NULL,
                skipped_count INTEGER NOT NULL,
                include_tv INTEGER NOT NULL,
                include_adult INTEGER NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static bool TryReadTitle(
        string line,
        IReadOnlyDictionary<string, int> columns,
        LocalImdbIndexOptions options,
        out LocalImdbTitle title,
        out int? year,
        out int? runtimeMinutes)
    {
        var values = line.Split('\t');
        string Field(string name) =>
            columns.TryGetValue(name, out var index) && index < values.Length
                ? values[index]
                : string.Empty;

        var type = Field("titleType");
        var allowed = MovieTypes.Contains(type) ||
            options.IncludeTv && TvTypes.Contains(type);
        var adult = Field("isAdult") == "1";
        var id = Field("tconst");
        if (!allowed || adult && !options.IncludeAdult || !IsImdbId(id))
        {
            title = null!;
            year = null;
            runtimeMinutes = null;
            return false;
        }

        var primaryTitle = NullToEmpty(Field("primaryTitle"));
        var originalTitle = NullToEmpty(Field("originalTitle"));
        if (primaryTitle.Length == 0)
        {
            title = null!;
            year = null;
            runtimeMinutes = null;
            return false;
        }

        year = ParseNullableInt(Field("startYear"));
        runtimeMinutes = ParseNullableInt(Field("runtimeMinutes"));
        title = new(
            id,
            type,
            primaryTitle,
            originalTitle.Length == 0 ? primaryTitle : originalTitle,
            year,
            runtimeMinutes);
        return true;
    }

    private static IReadOnlyDictionary<string, int> ParseColumns(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
            throw new InvalidDataException("The IMDb title dataset header is missing.");

        var required = new[]
        {
            "tconst",
            "titleType",
            "primaryTitle",
            "originalTitle",
            "isAdult",
            "startYear",
            "runtimeMinutes"
        };
        var columns = header.Split('\t')
            .Select((name, index) => (name, index))
            .ToDictionary(pair => pair.name, pair => pair.index, StringComparer.Ordinal);
        var missing = required.Where(name => !columns.ContainsKey(name)).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException(
                $"The IMDb title dataset is missing columns: {string.Join(", ", missing)}.");
        return columns;
    }

    private static IReadOnlyList<LocalImdbTitle> ReadTitles(
        SqliteCommand command,
        CancellationToken ct)
    {
        var results = new List<LocalImdbTitle>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            results.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5)));
        }
        return results;
    }

    internal static string NormalizeTitle(string value)
    {
        var normalized = value
            .Trim()
            .Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        var pendingSpace = false;
        foreach (var character in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetterOrDigit(character))
            {
                if (pendingSpace && builder.Length > 0)
                    builder.Append(' ');
                builder.Append(char.ToLowerInvariant(character));
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }
        return builder.ToString();
    }

    internal static string CreateFtsQuery(string title) =>
        string.Join(
            " AND ",
            NormalizeTitle(title)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal)
                .Select(token => $"{token}*"));

    private static int? ParseNullableInt(string value) =>
        !string.Equals(value, @"\N", StringComparison.Ordinal) &&
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    private static string NullToEmpty(string value) =>
        string.Equals(value, @"\N", StringComparison.Ordinal) ? string.Empty : value;

    private static bool IsImdbId(string value) =>
        value.Length > 2 &&
        value.StartsWith("tt", StringComparison.OrdinalIgnoreCase) &&
        value.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;

    private static void Report(
        IProgress<LocalImdbIndexProgress>? progress,
        string phase,
        long completed,
        long? total,
        string message) =>
        progress?.Report(new(phase, completed, total, message));

    private static void ReportDownloadProgress(
        IProgress<LocalImdbIndexProgress>? progress,
        DownloadProgress value) =>
        Report(
            progress,
            "Downloading",
            value.BytesRead,
            value.TotalBytes,
            value.TotalBytes.HasValue
                ? $"Downloading... {value.BytesRead / 1_000_000d:0.0} / {value.TotalBytes.Value / 1_000_000d:0.0} MB"
                : $"Downloading... {value.BytesRead / 1_000_000d:0.0} MB");

    private void DeleteTemporaryFiles()
    {
        DeleteIfExists(TemporaryDatabasePath);
        DeleteIfExists(TemporaryDatabasePath + "-journal");
        DeleteIfExists(TemporaryDatabasePath + "-wal");
        DeleteIfExists(TemporaryDatabasePath + "-shm");
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private sealed class ProgressReadStream(
        Stream inner,
        long? contentLength,
        Action<DownloadProgress> progress) : Stream
    {
        private long _bytesRead;
        private long _nextReport = 1_000_000;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _bytesRead;
            set => throw new NotSupportedException();
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            Report(read);
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            Report(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await inner
                .ReadAsync(buffer, cancellationToken)
                .ConfigureAwait(false);
            Report(read);
            return read;
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            var read = await inner
                .ReadAsync(buffer, offset, count, cancellationToken)
                .ConfigureAwait(false);
            Report(read);
            return read;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) =>
            throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        private void Report(int count)
        {
            _bytesRead += count;
            if (_bytesRead < _nextReport && count != 0)
                return;
            progress(new(_bytesRead, contentLength));
            _nextReport = _bytesRead + 1_000_000;
        }
    }

    private readonly record struct DownloadProgress(
        long BytesRead,
        long? TotalBytes);
}
