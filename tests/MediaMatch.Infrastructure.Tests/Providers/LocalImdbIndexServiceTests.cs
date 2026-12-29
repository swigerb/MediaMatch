using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class LocalImdbIndexServiceTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _directory =
        Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            nameof(LocalImdbIndexServiceTests),
            Guid.NewGuid().ToString("N"));

    public LocalImdbIndexServiceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task UpdateAsync_SyntheticNonSeekableDataset_FiltersAdultAndTvTitles()
    {
        var dataset = Compress(
            Header +
            Row("tt9000001", "movie", "Synthetic Alpha", "Synthetic Alpha", "2024", 0) +
            Row("tt9000002", "tvMovie", "Synthetic Television Movie", "Synthetic Television Movie", "2023", 0) +
            Row("tt9000003", "tvSeries", "Synthetic Series", "Synthetic Series", "2022", 0) +
            Row("tt9000004", "tvMiniSeries", "Synthetic Mini Series", "Synthetic Mini Series", "2021", 0) +
            Row("tt9000005", "movie", "Synthetic Adult Row", "Synthetic Adult Row", "2020", 1) +
            Row("tt9000006", "short", "Synthetic Short", "Synthetic Short", "2019", 0));
        var handler = new ResponseHandler(dataset);
        var progress = new List<LocalImdbIndexProgress>();
        using var service = CreateService(handler);

        var status = await service.UpdateAsync(
            new LocalImdbIndexOptions(IncludeTv: true),
            acceptTerms: true,
            new RecordingProgress(progress));

        status.IsInstalled.Should().BeTrue();
        status.TitleCount.Should().Be(4);
        progress.Select(item => item.Phase)
            .Should().Contain(["Downloading", "Indexing", "Finalizing", "Complete"]);
        (await service.SearchAsync("Synthetic Series", 2022))
            .Select(item => item.ImdbId)
            .Should().Equal("tt9000003");
        (await service.SearchAsync("Synthetic Adult Row", 2020)).Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAsync_DatasetLargerThanHttpClientBuffer_StillInstalls()
    {
        using var httpClient = new HttpClient(new ResponseHandler(Compress(
            Header + Row("tt9000001", "movie", "Synthetic Alpha", "Synthetic Alpha", "2024", 0))))
        {
            MaxResponseContentBufferSize = 1
        };
        using var service = new LocalImdbIndexService(httpClient, _directory);

        var status = await service.UpdateAsync(new(false), acceptTerms: true);

        status.TitleCount.Should().Be(1);
    }

    [Theory]
    [InlineData(true, 50, long.MaxValue)]
    [InlineData(false, 50, long.MaxValue)]
    [InlineData(false, long.MaxValue, 100)]
    public async Task UpdateAsync_DatasetOverLimit_KeepsInstalledIndex(
        bool statesLength,
        long maxDownloadBytes,
        long maxContentBytes)
    {
        var dataset = Compress(
            Header + Row("tt9000001", "movie", "Synthetic Alpha", "Synthetic Alpha", "2024", 0));
        using (var installed = CreateService(new ResponseHandler(dataset)))
            await installed.UpdateAsync(new(false), acceptTerms: true);
        using var service = new LocalImdbIndexService(
            new HttpClient(new ResponseHandler(dataset, statesLength: statesLength)),
            _directory)
        {
            MaxDownloadBytes = maxDownloadBytes,
            MaxContentBytes = maxContentBytes
        };

        var act = () => service.UpdateAsync(new(false), acceptTerms: true);

        (await act.Should().ThrowAsync<HttpRequestException>())
            .Which.HttpRequestError.Should().Be(HttpRequestError.ConfigurationLimitExceeded);
        File.Exists(service.TemporaryDatabasePath).Should().BeFalse();
        (await service.LookupAsync("tt9000001")).Should().NotBeNull();
    }

    [Fact]
    public async Task UpdateAsync_LineOverLimit_IsRefused()
    {
        using var service = CreateService(new ResponseHandler(Compress(
            Header + new string('a', 2 * 1024 * 1024))));

        var act = () => service.UpdateAsync(new(false), acceptTerms: true);

        (await act.Should().ThrowAsync<HttpRequestException>())
            .Which.HttpRequestError.Should().Be(HttpRequestError.ConfigurationLimitExceeded);
    }

    [Fact]
    public async Task SearchAsync_TitleAndYearUsesExactThenFtsAndReturnsExactImdbIds()
    {
        using var service = CreateService(new ResponseHandler(Compress(
            Header +
            Row("tt9100001", "movie", "Synthetic Signal", "Synthetic Signal", "2001", 0) +
            Row("tt9100002", "movie", "Synthetic Signal Returns", "Synthetic Signal Returns", "2002", 0) +
            Row("tt9100003", "movie", "Another Synthetic Signal", "Another Synthetic Signal", "2001", 0) +
            Row("tt9100004", "movie", "Synthetic Primary", "Le Signal Synthétique", "2003", 0))));
        await service.UpdateAsync(new(false), acceptTerms: true);

        var exact = await service.SearchAsync("synthetic signal", 2001);
        exact.Select(item => item.ImdbId).Should().Equal("tt9100001");

        var fallback = await service.SearchAsync("synthetic", 2001);
        fallback.Select(item => item.ImdbId)
            .Should().Contain(["tt9100001", "tt9100002", "tt9100003"]);

        (await service.LookupAsync("tt9100002"))!.PrimaryTitle
            .Should().Be("Synthetic Signal Returns");
        (await service.SearchAsync("Le Signal Synthétique", 2003))
            .Should().ContainSingle(item => item.ImdbId == "tt9100004");
    }

    [Fact]
    public async Task SearchAsync_LargeSyntheticIndex_UsesNormTitleYearIndexAndWarmMedianUnderGenerousBound()
    {
        var builder = new StringBuilder(4_000_000);
        builder.Append(Header);
        for (var index = 0; index < 50_000; index++)
        {
            builder.Append(Row(
                $"tt{9200000 + index}",
                "movie",
                $"Synthetic Fixture {index:D5}",
                $"Synthetic Fixture {index:D5}",
                (1980 + index % 40).ToString(),
                0));
        }
        using var service = CreateService(new ResponseHandler(Compress(builder.ToString())));
        await service.UpdateAsync(new(false), acceptTerms: true);

        await service.SearchAsync("Synthetic Fixture 49999", 2019);
        var timings = new List<double>();
        for (var run = 0; run < 31; run++)
        {
            var stopwatch = Stopwatch.StartNew();
            var result = await service.SearchAsync("Synthetic Fixture 49999", 2019);
            stopwatch.Stop();
            result.Should().ContainSingle(item => item.ImdbId == "tt9249999");
            timings.Add(stopwatch.Elapsed.TotalMilliseconds);
        }
        var median = timings.OrderBy(value => value).ElementAt(timings.Count / 2);
        _output.WriteLine(
            $"Warm median lookup over 50,000 synthetic rows: {median:0.000} ms");
        median.Should().BeLessThan(100, $"measured warm median was {median:0.000} ms");

        await using var connection = OpenDatabase();
        await using var plan = connection.CreateCommand();
        plan.CommandText =
            "EXPLAIN QUERY PLAN SELECT tconst FROM titles " +
            "WHERE norm_title = $title AND start_year = $year;";
        plan.Parameters.AddWithValue("$title", "synthetic fixture 49999");
        plan.Parameters.AddWithValue("$year", 2019);
        await using var reader = await plan.ExecuteReaderAsync();
        var details = new List<string>();
        while (await reader.ReadAsync())
            details.Add(reader.GetString(3));
        details.Should().Contain(detail =>
            detail.Contains("titles_norm_year", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UpdateAsync_WithoutTermsAcceptance_DoesNotSendRequest()
    {
        var handler = new ResponseHandler(Compress(Header));
        using var service = CreateService(handler);

        var action = () => service.UpdateAsync(new(false), acceptTerms: false);

        await action.Should().ThrowAsync<LocalImdbTermsNotAcceptedException>();
        handler.RequestCount.Should().Be(0);
        File.Exists(DatabasePath).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAsync_CancellationOrFailure_PreservesExistingIndexByteForByte(
        bool cancel)
    {
        var initial = CreateService(new ResponseHandler(Compress(
            Header + Row("tt9300001", "movie", "Original Synthetic", "Original Synthetic", "2024", 0))));
        await initial.UpdateAsync(new(false), acceptTerms: true);
        var originalHash = await HashAsync(DatabasePath);
        initial.Dispose();

        var nextData = Compress(
            Header +
            Row("tt9300002", "movie", "Replacement Synthetic", "Replacement Synthetic", "2025", 0));
        ResponseHandler handler = cancel
            ? new ResponseHandler(nextData, cancelAfterBytes: 32)
            : new ResponseHandler([0x01, 0x02, 0x03]);
        using var failed = CreateService(handler);
        var cancellation = cancel
            ? handler.Cancellation
            : CancellationToken.None;

        var action = () => failed.UpdateAsync(new(false), acceptTerms: true, ct: cancellation);

        if (cancel)
            await action.Should().ThrowAsync<OperationCanceledException>();
        else
            await action.Should().ThrowAsync<InvalidDataException>();
        (await HashAsync(DatabasePath)).Should().Be(originalHash);
        File.Exists(Path.Combine(_directory, "index", "imdb.db.tmp")).Should().BeFalse();
        (await failed.SearchAsync("Original Synthetic", 2024))
            .Should().ContainSingle(item => item.ImdbId == "tt9300001");
    }

    [Fact]
    public async Task SearchAsync_DuringStalledRefresh_UsesInstalledIndexPromptly()
    {
        using (var initial = CreateService(new ResponseHandler(Compress(
                   Header +
                   Row(
                       "tt9350001",
                       "movie",
                       "Synthetic Installed",
                       "Synthetic Installed",
                       "2024",
                       0)))))
        {
            await initial.UpdateAsync(new(false), acceptTerms: true);
        }

        var handler = new BlockingResponseHandler();
        using var refreshing = CreateService(handler);
        using var cancellation = new CancellationTokenSource();
        var update = refreshing.UpdateAsync(
            new(false),
            acceptTerms: true,
            ct: cancellation.Token);
        try
        {
            await handler.RequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));

            var search = refreshing.SearchAsync("Synthetic Installed", 2024);
            var completed = await Task.WhenAny(search, Task.Delay(TimeSpan.FromSeconds(60)));

            completed.Should().BeSameAs(search);
            (await search).Should().ContainSingle(item => item.ImdbId == "tt9350001");
            update.IsCompleted.Should().BeFalse();
        }
        finally
        {
            cancellation.Cancel();
            try
            {
                await update.WaitAsync(TimeSpan.FromSeconds(60));
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private LocalImdbIndexService CreateService(HttpMessageHandler handler) =>
        new(new HttpClient(handler), _directory);

    private string DatabasePath =>
        Path.Combine(_directory, "index", "imdb.db");

    private SqliteConnection OpenDatabase()
    {
        var connection = new SqliteConnection(
            $"Data Source={DatabasePath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        return connection;
    }

    private static async Task<string> HashAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    }

    private static string Row(
        string id,
        string type,
        string primary,
        string original,
        string year,
        int adult) =>
        $"{id}\t{type}\t{primary}\t{original}\t{adult}\t{year}\t\\N\t120\n";

    private static byte[] Compress(string value)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(value));
        }
        return output.ToArray();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private const string Header =
        "tconst\ttitleType\tprimaryTitle\toriginalTitle\tisAdult\tstartYear\tendYear\truntimeMinutes\tgenres\n";

    private sealed class ResponseHandler(
        byte[] compressed,
        int? cancelAfterBytes = null,
        bool statesLength = true) : HttpMessageHandler
    {
        private readonly CancellationTokenSource _cancellation = new();

        public int RequestCount { get; private set; }

        public CancellationToken Cancellation => _cancellation.Token;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            request.RequestUri.Should().Be(LocalImdbIndexService.DatasetUrl);
            var content = new StreamHttpContent(
                compressed,
                cancelAfterBytes,
                _cancellation,
                statesLength);
            content.Headers.LastModified = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content
            });
        }
    }

    private sealed class RecordingProgress(
        ICollection<LocalImdbIndexProgress> values) :
        IProgress<LocalImdbIndexProgress>
    {
        public void Report(LocalImdbIndexProgress value) =>
            values.Add(value);
    }

    private sealed class BlockingResponseHandler : HttpMessageHandler
    {
        public TaskCompletionSource RequestStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    private sealed class StreamHttpContent(
        byte[] bytes,
        int? cancelAfterBytes,
        CancellationTokenSource cancellation,
        bool statesLength) : HttpContent
    {
        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context) =>
            stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = bytes.Length;
            return statesLength;
        }

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(
                new NonSeekableStream(bytes, cancelAfterBytes, cancellation));
    }

    private sealed class NonSeekableStream(
        byte[] bytes,
        int? cancelAfterBytes,
        CancellationTokenSource cancellation) : Stream
    {
        private readonly MemoryStream _inner = new(bytes, writable: false);
        private int _bytesRead;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _bytesRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadCore(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) => ReadCore(buffer);

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await _inner
                .ReadAsync(buffer, cancellationToken)
                .ConfigureAwait(false);
            _bytesRead += read;
            if (cancelAfterBytes.HasValue && _bytesRead >= cancelAfterBytes.Value)
            {
                cancellation.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) =>
            throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }

        private int ReadCore(Span<byte> buffer)
        {
            var read = _inner.Read(buffer);
            _bytesRead += read;
            if (cancelAfterBytes.HasValue && _bytesRead >= cancelAfterBytes.Value)
                cancellation.Cancel();
            return read;
        }
    }
}
