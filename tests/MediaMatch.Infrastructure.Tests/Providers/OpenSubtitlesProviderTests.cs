using System.Globalization;
using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class OpenSubtitlesProviderTests
{
    private static readonly ApiConfiguration DefaultConfig = new();
    private static readonly ApiKeySettings ConfiguredKeys = new() { OpenSubtitlesApiKey = "test-key" };
    private static readonly ApiKeySettings EmptyKeys = new() { OpenSubtitlesApiKey = "" };

    private static OpenSubtitlesProvider CreateProvider(
        HttpMessageHandler handler,
        ApiKeySettings? keys = null,
        Core.Providers.IProviderFailureDiagnostics? diagnostics = null)
    {
        var httpClient = new HttpClient(handler);
        var mmHttp = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        return new OpenSubtitlesProvider(
            mmHttp,
            DefaultConfig,
            keys ?? ConfiguredKeys,
            NullLogger<OpenSubtitlesProvider>.Instance,
            failureDiagnostics: diagnostics);
    }

    private static Mock<HttpMessageHandler> CreateVerifiableMockHandler(HttpStatusCode statusCode, string content)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            })
            .Verifiable();
        return handler;
    }

    [Fact]
    public async Task SearchAsync_NoApiKey_ReturnsEmpty()
    {
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, "{}");
        var provider = CreateProvider(handler.Object, EmptyKeys);

        var results = await provider.SearchAsync("test", "en");

        results.Should().BeEmpty();
        handler.Protected().Verify("SendAsync", Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SearchByHashAsync_NoApiKey_ReturnsEmpty()
    {
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, "{}");
        var provider = CreateProvider(handler.Object, EmptyKeys);

        var results = await provider.SearchByHashAsync("abc123", 1024, "en");

        results.Should().BeEmpty();
        handler.Protected().Verify("SendAsync", Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SearchByHashAsync_ReturnsAndMarksOnlyExactMatches()
    {
        const string json = """
            {
                "data": [
                    {"attributes": {"release": "Other", "language": "en", "moviehash_match": false,
                        "files": [{"file_id": 41, "file_name": "other.srt"}]}},
                    {"attributes": {"release": "Exact", "language": "en", "moviehash_match": true,
                        "files": [{"file_id": 42, "file_name": "exact.srt"}]}},
                    {"attributes": {"release": "Unmarked", "language": "en",
                        "files": [{"file_id": 43, "file_name": "unmarked.srt"}]}}
                ]
            }
            """;
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, json);
        var provider = CreateProvider(handler.Object);

        var results = await provider.SearchByHashAsync("8e245d9679d31e12", 12_909_756, "en");

        results.Should().ContainSingle();
        results[0].Name.Should().Be("Exact");
        results[0].DownloadUrl.Should().Be("42");
        results[0].IsExactMatch.Should().BeTrue();
        handler.Protected().Verify("SendAsync", Times.Once(),
            ItExpr.Is<HttpRequestMessage>(request =>
                request.Method == HttpMethod.Get &&
                request.RequestUri!.AbsolutePath == "/api/v1/subtitles" &&
                request.RequestUri.Query ==
                    "?moviehash=8e245d9679d31e12&moviehash_match=only&languages=en"),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public void IsConfigured_WithApiKey_ReturnsTrue()
    {
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, "{}");
        var provider = CreateProvider(handler.Object, ConfiguredKeys);

        provider.IsConfigured.Should().BeTrue();
    }

    [Fact]
    public void IsConfigured_WithoutApiKey_ReturnsFalse()
    {
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, "{}");
        var provider = CreateProvider(handler.Object, EmptyKeys);

        provider.IsConfigured.Should().BeFalse();
    }

    [Fact]
    public async Task SearchAsync_WithApiKey_ReturnsResults()
    {
        const string json = """
            {
                "data": [{
                    "attributes": {
                        "release": "Test.Sub",
                        "language": "en",
                        "download_count": 100,
                        "format": "srt",
                        "moviehash_match": false,
                        "files": [{"file_id": 42, "file_name": "test.srt"}]
                    }
                }]
            }
            """;
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, json);
        var provider = CreateProvider(handler.Object, ConfiguredKeys);

        var results = await provider.SearchAsync("test movie", "en");

        results.Should().ContainSingle();
        results[0].Name.Should().Be("Test.Sub");
        results[0].Language.Should().Be("en");
        results[0].DownloadUrl.Should().Be("42");
        results[0].Downloads.Should().Be(100);
        results[0].FileName.Should().Be("test.srt");
    }

    [Theory]
    [InlineData("", "Episode.en.srt", "Episode.en.srt")]
    [InlineData("ass", "Show.S01E01.ass", "Show.S01E01.srt")]
    [InlineData(null, "The.Matrix.1999.720p.HDDVD.DTS.x264-ESiR", "The.Matrix.1999.720p.HDDVD.DTS.x264-ESiR.srt")]
    public async Task SearchAsync_DescribesDownloadsAsSubRipFiles(
        string? format, string fileName, string expectedFileName)
    {
        var json = $$"""
            {
                "data": [{
                    "attributes": {
                        "release": "Release",
                        "language": "en",
                        "download_count": 7,
                        "format": {{(format is null ? "null" : $"\"{format}\"")}},
                        "files": [{"file_id": 9, "file_name": "{{fileName}}"}]
                    }
                }]
            }
            """;
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, json);
        var provider = CreateProvider(handler.Object);

        var results = await provider.SearchAsync("test", "en");

        results.Should().ContainSingle();
        results[0].Format.Should().Be(Core.Models.SubtitleFormat.SubRip);
        results[0].DownloadUrl.Should().Be("9");
        results[0].Downloads.Should().Be(7);
        results[0].FileName.Should().Be(expectedFileName);
    }

    [Fact]
    public async Task SearchAsync_AllLanguages_OmitsUnsupportedLanguageFilter()
    {
        Uri? requestedUri = null;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
                requestedUri = request.RequestUri)
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[]}""", Encoding.UTF8, "application/json")
            });
        var provider = CreateProvider(handler.Object);

        await provider.SearchAsync("test", "all");

        requestedUri.Should().NotBeNull();
        requestedUri!.Query.Should().NotContain("languages=");
    }

    [Fact]
    public async Task SearchAsync_LegitimateEmptyEnvelope_RemainsSuccessfulEmptyResult()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var handler = CreateVerifiableMockHandler(
            HttpStatusCode.OK,
            """{"data":[]}""");
        var provider = CreateProvider(handler.Object, diagnostics: diagnostics);
        using var scope = diagnostics.BeginScope();

        var results = await provider.SearchAsync("test", "en");

        results.Should().BeEmpty();
        scope.Failures.Should().BeEmpty();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"data":null}""")]
    public async Task SearchAsync_MalformedEnvelope_RecordsRequestFailure(
        string responseBody)
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, responseBody);
        var provider = CreateProvider(handler.Object, diagnostics: diagnostics);
        using var scope = diagnostics.BeginScope();

        var results = await provider.SearchAsync("test", "en");

        results.Should().BeEmpty();
        scope.Failures.Should().ContainSingle()
            .Which.Kind.Should().Be(
                Core.Providers.ProviderFailureKind.RequestError);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, Core.Providers.ProviderFailureKind.Authentication)]
    [InlineData(HttpStatusCode.Forbidden, Core.Providers.ProviderFailureKind.Authentication)]
    [InlineData(HttpStatusCode.TooManyRequests, Core.Providers.ProviderFailureKind.Throttled)]
    [InlineData(HttpStatusCode.InternalServerError, Core.Providers.ProviderFailureKind.ServerError)]
    public async Task SearchAsync_RequestFailure_RecordsActionableFailure(
        HttpStatusCode statusCode,
        Core.Providers.ProviderFailureKind expectedKind)
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var handler = CreateVerifiableMockHandler(statusCode, """{"error":"rejected"}""");
        var provider = CreateProvider(handler.Object, diagnostics: diagnostics);
        using var scope = diagnostics.BeginScope();

        var results = await provider.SearchAsync("test", "en");

        results.Should().BeEmpty();
        scope.Failures.Should().ContainSingle()
            .Which.Kind.Should().Be(expectedKind);
        scope.Failures[0].Message.Should().NotContain("test-key");
    }

    [Fact]
    public async Task SearchAsync_TransportFailure_IsNotReportedAsEmptySuccess()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("network unavailable"));
        var provider = CreateProvider(handler.Object, diagnostics: diagnostics);
        using var scope = diagnostics.BeginScope();

        var results = await provider.SearchAsync("test", "en");

        results.Should().BeEmpty();
        scope.Failures.Should().ContainSingle()
            .Which.Kind.Should().Be(
                Core.Providers.ProviderFailureKind.RequestError);
    }

    [Fact]
    public async Task SearchAsync_Cancellation_PreservesCancellation()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());
        var provider = CreateProvider(handler.Object);

        var act = () => provider.SearchAsync("test", "en");

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task SearchAsync_CallerCancels_CancelsTheRequestInFlight()
    {
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCancelled = false;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage _, CancellationToken token) =>
            {
                requestStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    requestCancelled = true;
                    throw;
                }

                return new HttpResponseMessage(HttpStatusCode.OK);
            });
        var provider = CreateProvider(handler.Object);
        using var cancellation = new CancellationTokenSource();

        var search = provider.SearchAsync("From", "en", cancellation.Token);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();

        await search.Awaiting(task => task.WaitAsync(TimeSpan.FromSeconds(10)))
            .Should().ThrowAsync<OperationCanceledException>();
        requestCancelled.Should().BeTrue("a cancelled subtitle search must stop its HTTP request");
    }

    [Fact]
    public async Task DownloadAsync_UsesSharedHttpPolicyForLinkDownload()
    {
        var requestedUris = new List<Uri>();
        string? downloadBody = null;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                requestedUris.Add(request.RequestUri!);
                if (request.Method == HttpMethod.Post)
                    downloadBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return request.Method == HttpMethod.Post
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """{"link":"https://download.test/file.srt"}""",
                            Encoding.UTF8,
                            "application/json")
                    }
                    : new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent("subtitle bytes"u8.ToArray())
                    };
            });
        var provider = CreateProvider(handler.Object);

        await using var stream = await provider.DownloadAsync(
            new Core.Models.SubtitleDescriptor(
                "Test",
                "en",
                Core.Models.SubtitleFormat.SubRip,
                "OpenSubtitles",
                "42"));
        using var reader = new StreamReader(stream, Encoding.UTF8);

        (await reader.ReadToEndAsync()).Should().Be("subtitle bytes");
        requestedUris.Select(uri => uri.Host).Should().Equal(
            "api.opensubtitles.com",
            "download.test");
        downloadBody.Should().Be("""{"file_id":42,"sub_format":"srt"}""");
    }

    [Fact]
    public async Task SearchThenSave_ExtensionlessProviderFileName_SavesSrtNextToMedia()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath switch
                {
                    "/api/v1/subtitles" => new StringContent(
                        """{"data":[{"attributes":{"release":"720p.HDDVD.DTS.x264-ESiR","language":"en","files":[{"file_id":42,"file_name":"The.Matrix.1999.720p.HDDVD.DTS.x264-ESiR"}]}}]}""",
                        Encoding.UTF8,
                        "application/json"),
                    "/api/v1/download" => new StringContent(
                        """{"link":"https://download.test/file.srt","remaining":98}""",
                        Encoding.UTF8,
                        "application/json"),
                    _ => new StringContent("1\r\n00:00:01,000 --> 00:00:02,000\r\nHello\r\n"),
                },
            });
        var provider = CreateProvider(handler.Object);
        var root = Directory.CreateTempSubdirectory("mediamatch_opensubtitles_").FullName;
        try
        {
            var results = await provider.SearchAsync("The.Matrix.1999", "en");
            var service = new Application.Services.SubtitleDownloadService(
                [provider], NullLogger<Application.Services.SubtitleDownloadService>.Instance);

            var path = await service.DownloadAndSaveAsync(results.Single(), root);

            Path.GetFileName(path).Should().Be("The.Matrix.1999.720p.HDDVD.DTS.x264-ESiR.en.srt");
            (await File.ReadAllTextAsync(path)).Should().Contain(" --> ");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"link":"https://download.test/file.srt","remaining":99,"reset_time_utc":"2026-12-26T04:00:00.000Z"}""", 99, "2026-12-26T04:00:00+00:00")]
    [InlineData("""{"link":"https://download.test/file.srt","remaining":"7","reset_time_utc":"soon"}""", 7, null)]
    [InlineData("""{"link":"https://download.test/file.srt"}""", null, null)]
    public async Task DownloadAsync_ReportsRemainingQuotaFromDownloadResponse(
        string downloadResponse, int? remaining, string? resetsAt)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
                request.Method == HttpMethod.Post
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(downloadResponse, Encoding.UTF8, "application/json")
                    }
                    : new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent("subtitle bytes"u8.ToArray())
                    });
        var provider = CreateProvider(handler.Object);
        provider.LastDownloadQuota.Should().BeNull();

        await using var stream = await provider.DownloadAsync(
            new Core.Models.SubtitleDescriptor(
                "Test", "en", Core.Models.SubtitleFormat.SubRip, "OpenSubtitles", "42"));

        provider.LastDownloadQuota.Should().Be(remaining is null
            ? null
            : new SubtitleDownloadQuota(
                remaining.Value,
                resetsAt is null ? null : DateTimeOffset.Parse(resetsAt, CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task DownloadAsync_AuthenticationFailure_RecordsActionableFailure()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var handler = CreateVerifiableMockHandler(
            HttpStatusCode.Unauthorized,
            """{"error":"unauthorized"}""");
        var provider = CreateProvider(handler.Object, diagnostics: diagnostics);
        using var scope = diagnostics.BeginScope();

        var act = () => provider.DownloadAsync(
            new Core.Models.SubtitleDescriptor(
                "Test",
                "en",
                Core.Models.SubtitleFormat.SubRip,
                "OpenSubtitles",
                "42"));

        await act.Should().ThrowAsync<HttpRequestException>();
        scope.Failures.Should().ContainSingle()
            .Which.Kind.Should().Be(
                Core.Providers.ProviderFailureKind.Authentication);
    }
}
