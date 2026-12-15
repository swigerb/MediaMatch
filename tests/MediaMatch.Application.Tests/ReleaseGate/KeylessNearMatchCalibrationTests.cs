using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class KeylessNearMatchCalibrationTests
{
    [KeylessLiveFact]
    [Trait("Category", "Live")]
    public async Task LiveTvMaze_WrongSeasonAndUnrelatedTitle_AreNeverApplyReady()
    {
        var config = new ApiConfiguration();
        using var client = CreateLiveClient();
        var http = new MediaMatchHttpClient(
            client,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 2,
            operationTimeout: TimeSpan.FromSeconds(30),
            maxRetryDelay: TimeSpan.FromSeconds(10));
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Directory.CreateTempSubdirectory("mediamatch_live_cache_");
        var cache = new MetadataCache(
            memory,
            persistentCacheDirectory: cacheDirectory.FullName);
        var provider = new TvMazeEpisodeProvider(
            http,
            cache,
            config,
            NullLogger<TvMazeEpisodeProvider>.Instance);
        var pipeline = new MatchingPipeline([provider], []);

        var wrongSeason = await ProcessTemporaryAsync(
            pipeline,
            "Sherlock.S02E05.mkv");
        wrongSeason.IsApplyReady.Should().BeFalse();

        var unrelatedTitle = await ProcessTemporaryAsync(
            pipeline,
            "The.Office.S02E05.mkv");
        unrelatedTitle.IsApplyReady.Should().BeFalse();
        (unrelatedTitle.IsAmbiguous || !unrelatedTitle.IsMatch).Should().BeTrue();
    }

    [KeylessLiveFact]
    [Trait("Category", "Live")]
    public async Task LiveWikidata_RemakeYearMismatch_IsNeverApplyReady()
    {
        var config = new ApiConfiguration();
        using var client = CreateLiveClient();
        var http = new MediaMatchHttpClient(
            client,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 2,
            operationTimeout: TimeSpan.FromSeconds(30),
            maxRetryDelay: TimeSpan.FromSeconds(10));
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Directory.CreateTempSubdirectory("mediamatch_live_cache_");
        var cache = new MetadataCache(
            memory,
            persistentCacheDirectory: cacheDirectory.FullName);
        var provider = new WikidataMovieProvider(
            http,
            cache,
            config,
            NullLogger<WikidataMovieProvider>.Instance);
        var pipeline = new MatchingPipeline([], [provider]);

        var mismatch = await ProcessTemporaryAsync(
            pipeline,
            "The.Fly.1990.mkv");
        mismatch.IsApplyReady.Should().BeFalse();
    }

    [Theory]
    [InlineData("Sherlock.S02E05.mkv")]
    [InlineData("The.Office.S02E05.mkv")]
    public async Task OfflineTvMazeFixtures_NearMatchesNeverApply(string fileName)
    {
        var handler = CreateTvMazeHandler();
        using var httpClient = new HttpClient(handler.Object);
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "MediaMatch/0.3.0-preview.8 (https://github.com/swigerb/MediaMatch; .NET 11)");
        var http = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0,
            operationTimeout: TimeSpan.FromSeconds(10),
            maxRetryDelay: TimeSpan.FromSeconds(1));
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Directory.CreateTempSubdirectory("mediamatch_fixture_cache_");
        var cache = new MetadataCache(
            memory,
            persistentCacheDirectory: cacheDirectory.FullName);
        var provider = new TvMazeEpisodeProvider(
            http,
            cache,
            new ApiConfiguration
            {
                TvMazeBaseUrl = "https://api.tvmaze.com",
                CacheTtlMinutes = 60
            },
            NullLogger<TvMazeEpisodeProvider>.Instance);
        var pipeline = new MatchingPipeline([provider], []);

        var result = await ProcessTemporaryAsync(pipeline, fileName);

        result.IsApplyReady.Should().BeFalse(fileName);
        (result.IsAmbiguous || !result.IsMatch).Should().BeTrue(fileName);
    }

    [Theory]
    [InlineData("The.Fly.1990.mkv")]
    [InlineData("The.Fly.1959.mkv")]
    public async Task OfflineWikidataFixtures_RemakeYearMismatchesNeverApply(string fileName)
    {
        var handler = CreateWikidataHandler();
        using var httpClient = new HttpClient(handler.Object);
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "MediaMatch/0.3.0-preview.8 (https://github.com/swigerb/MediaMatch; .NET 11)");
        var http = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0,
            operationTimeout: TimeSpan.FromSeconds(10),
            maxRetryDelay: TimeSpan.FromSeconds(1));
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Directory.CreateTempSubdirectory("mediamatch_fixture_cache_");
        var cache = new MetadataCache(
            memory,
            persistentCacheDirectory: cacheDirectory.FullName);
        var provider = new WikidataMovieProvider(
            http,
            cache,
            new ApiConfiguration
            {
                WikidataBaseUrl = "https://www.wikidata.org/w/api.php",
                CacheTtlMinutes = 60
            },
            NullLogger<WikidataMovieProvider>.Instance);
        var pipeline = new MatchingPipeline([], [provider]);

        var result = await ProcessTemporaryAsync(pipeline, fileName);

        result.IsApplyReady.Should().BeFalse(fileName);
        (result.IsAmbiguous || !result.IsMatch).Should().BeTrue(fileName);
    }

    private static HttpClient CreateLiveClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "MediaMatch/0.3.0-preview.8 (https://github.com/swigerb/MediaMatch; .NET 11)");
        return client;
    }

    private static async Task<MatchResult> ProcessTemporaryAsync(
        MatchingPipeline pipeline,
        string fileName)
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_near_match_live_");
        try
        {
            var path = Path.Combine(directory.FullName, fileName);
            await File.WriteAllTextAsync(path, "MediaMatch keyless near-match test payload");
            return await pipeline.ProcessAsync(path);
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    private static Mock<HttpMessageHandler> CreateTvMazeHandler()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                var query = request.RequestUri.Query;
                string fixture;
                if (path.EndsWith("/search/shows", StringComparison.Ordinal))
                {
                    fixture = query.Contains("Sherlock", StringComparison.Ordinal)
                        ? "tvmaze-sherlock-search.json"
                        : "tvmaze-the-office-search.json";
                }
                else if (path.EndsWith("/shows/335/episodes", StringComparison.Ordinal))
                {
                    fixture = "tvmaze-sherlock-episodes.json";
                }
                else if (path.EndsWith("/shows/526/episodes", StringComparison.Ordinal))
                {
                    fixture = "tvmaze-the-office-us-episodes.json";
                }
                else if (path.EndsWith("/shows/1292/episodes", StringComparison.Ordinal))
                {
                    fixture = "tvmaze-the-office-uk-episodes.json";
                }
                else if (path.EndsWith("/shows/526", StringComparison.Ordinal))
                {
                    return CreateJsonResponse(
                        """{"id":526,"name":"The Office","premiered":"2005-03-24"}""");
                }
                else if (path.EndsWith("/shows/1292", StringComparison.Ordinal))
                {
                    return CreateJsonResponse(
                        """{"id":1292,"name":"The Office","premiered":"2001-07-09"}""");
                }
                else
                {
                    throw new InvalidOperationException(
                        $"Unexpected TVMaze request: {request.RequestUri}");
                }

                return CreateJsonResponse(ReadFixture(fixture));
            });
        return handler;
    }

    private static Mock<HttpMessageHandler> CreateWikidataHandler()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                var query = request.RequestUri!.Query;
                var fixture = query.Contains("action=wbsearchentities", StringComparison.Ordinal)
                    ? "wikidata-the-fly-search.json"
                    : query.Contains("action=wbgetentities", StringComparison.Ordinal)
                        ? "wikidata-the-fly-entities.json"
                        : throw new InvalidOperationException(
                            $"Unexpected Wikidata request: {request.RequestUri}");
                return CreateJsonResponse(ReadFixture(fixture));
            });
        return handler;
    }

    private static HttpResponseMessage CreateJsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static string ReadFixture(string fileName) =>
        File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "KeylessNearMatch",
            fileName));

    public sealed class KeylessLiveFactAttribute : FactAttribute
    {
        public KeylessLiveFactAttribute()
        {
            if (!string.Equals(
                Environment.GetEnvironmentVariable("MEDIAMATCH_LIVE_TESTS"),
                "1",
                StringComparison.Ordinal))
            {
                Skip = "Set MEDIAMATCH_LIVE_TESTS=1 to run keyless live calibration.";
            }
        }
    }
}
