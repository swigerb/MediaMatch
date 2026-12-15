using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class JikanCompletenessAndSeasonTests
{
    private static readonly ApiConfiguration Config = new()
    {
        JikanBaseUrl = "https://api.jikan.test/v4",
        CacheTtlMinutes = 60
    };

    [Fact]
    public async Task GetEpisodesAsync_PagedFetchFailsOnSecondPage_DoesNotCachePartialList()
    {
        var cacheDirectory = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "JikanCompletenessAndSeasonTests",
            Guid.NewGuid().ToString("N"));
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: cacheDirectory);
        var detailsRequests = 0;
        var episodePageRequests = 0;
        var handler = MockHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/anime/21", StringComparison.Ordinal))
            {
                detailsRequests++;
                return Json(
                    HttpStatusCode.OK,
                    """{"data":{"mal_id":21,"title":"One Piece","status":"Finished Airing","episodes":250}}""");
            }

            episodePageRequests++;
            var page = request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal);
            if (page)
                return Json(HttpStatusCode.InternalServerError, "{}");

            return Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":true,"last_visible_page":3},"data":[{"mal_id":1,"title":"Episode 1"},{"mal_id":2,"title":"Episode 2"}]}""");
        });
        var provider = CreateJikan(handler.Object, cache);

        try
        {
            var first = await provider.GetEpisodesAsync("21@1");
            var second = await provider.GetEpisodesAsync("21@1");

            first.Should().HaveCount(2);
            second.Should().HaveCount(2);
            detailsRequests.Should().Be(1);
            episodePageRequests.Should().Be(4);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
                Directory.Delete(cacheDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task GetEpisodesAsync_FullySuccessfulPagedFetch_CachesCompleteList()
    {
        var cacheDirectory = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "JikanCompletenessAndSeasonTests",
            Guid.NewGuid().ToString("N"));
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: cacheDirectory);
        var detailsRequests = 0;
        var episodePageRequests = 0;
        var handler = MockHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/anime/21", StringComparison.Ordinal))
            {
                detailsRequests++;
                return Json(
                    HttpStatusCode.OK,
                    """{"data":{"mal_id":21,"title":"One Piece","status":"Finished Airing","episodes":250}}""");
            }

            episodePageRequests++;
            var page = request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal);
            if (page)
            {
                return Json(
                    HttpStatusCode.OK,
                    """{"pagination":{"has_next_page":false,"last_visible_page":2},"data":[{"mal_id":101,"title":"Episode 101"},{"mal_id":102,"title":"Episode 102"}]}""");
            }

            return Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":true,"last_visible_page":2},"data":[{"mal_id":1,"title":"Episode 1"},{"mal_id":2,"title":"Episode 2"}]}""");
        });
        var provider = CreateJikan(handler.Object, cache);

        try
        {
            var first = await provider.GetEpisodesAsync("21@1");
            var second = await provider.GetEpisodesAsync("21@1");

            first.Should().HaveCount(4);
            second.Should().HaveCount(4);
            detailsRequests.Should().Be(1);
            episodePageRequests.Should().Be(2);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
                Directory.Delete(cacheDirectory, recursive: true);
        }
    }

    private static JikanMetadataProvider CreateJikan(
        HttpMessageHandler handler,
        MetadataCache cache) =>
        new(
            new MediaMatchHttpClient(
                new HttpClient(handler),
                NullLogger<MediaMatchHttpClient>.Instance,
                0),
            cache,
            Config,
            new AppSettings(),
            NullLogger<JikanMetadataProvider>.Instance);

    private static Mock<HttpMessageHandler> MockHandler(
        Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> response)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(response);
        return handler;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string content) =>
        new(status)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
}
