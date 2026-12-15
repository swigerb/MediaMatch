using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Application.Tests.Pipeline;

public sealed class AnimeProviderPipelineRegressionTests
{
    private static readonly ApiConfiguration Config = new()
    {
        AniListBaseUrl = "https://graphql.anilist.test",
        JikanBaseUrl = "https://api.jikan.test/v4",
        CacheTtlMinutes = 60
    };

    [Fact]
    public async Task MatchingPipeline_JikanNearTitle_RequiresProviderSuppliedExactTitle()
    {
        var cacheDirectory = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "AnimeProviderPipelineRegressionTests",
            Guid.NewGuid().ToString("N"));
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var metadataCache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: cacheDirectory);
        var aniListRequests = 0;
        var aniListHandler = MockHandler((_, _) =>
        {
            aniListRequests++;
            return Json("""{"data":{"Page":{"media":[]}}}""");
        });
        var jikanRequests = 0;
        var jikanEpisodeRequests = 0;
        var jikanHandler = MockHandler((request, _) =>
        {
            jikanRequests++;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/episodes", StringComparison.Ordinal))
            {
                jikanEpisodeRequests++;
                return Json(
                    """{"pagination":{"has_next_page":false},"data":[{"mal_id":5,"title":"The Fifth Episode"}]}""");
            }

            if (path.EndsWith("/anime/30307", StringComparison.Ordinal))
            {
                return Json(
                    """{"data":{"mal_id":30307,"title":"Monster Musume no Iru Nichijou","title_english":"Monster Musume: Everyday Life with Monster Girls","title_synonyms":["Monster Musume"],"episodes":12,"status":"Finished Airing"}}""");
            }

            return Json(
                """{"data":[{"mal_id":30307,"title":"Monster Musume no Iru Nichijou","title_english":"Monster Musume: Everyday Life with Monster Girls","title_synonyms":["Monster Musume"],"episodes":12,"status":"Finished Airing"}]}""");
        });
        var settings = new AppSettings { EnableOpportunisticMode = false };
        var jikan = CreateJikan(jikanHandler.Object, metadataCache, settings);
        var aniList = CreateAniList(
            aniListHandler.Object,
            metadataCache,
            settings,
            jikan);
        var registry = new MediaProviderRegistry([aniList, jikan]);
        var pipeline = new MatchingPipeline(
            [jikan],
            [],
            appSettings: settings,
            providerRegistry: registry,
            tieredResolver: new TieredMetadataResolver(
                registry,
                new ResolvedIdentityCache(metadataCache),
                []));

        try
        {
            var nearTitle = await pipeline.ProcessAsync(
                @"C:\media\Monster - 05.mkv",
                new MatchingOptions(MediaType.Anime));
            var exactTitle = await pipeline.ProcessAsync(
                @"C:\media\Monster Musume - 05.mkv",
                new MatchingOptions(MediaType.Anime));

            nearTitle.IsMatch.Should().BeFalse();
            nearTitle.IsApplyReady.Should().BeFalse();
            exactTitle.IsMatch.Should().BeTrue();
            exactTitle.IsApplyReady.Should().BeTrue();
            exactTitle.Episode!.SeriesName.Should().Be(
                "Monster Musume: Everyday Life with Monster Girls");
            exactTitle.Episode.EpisodeNumber.Should().Be(5);
            aniListRequests.Should().Be(2);
            jikanRequests.Should().Be(4);
            jikanEpisodeRequests.Should().Be(1);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
                Directory.Delete(cacheDirectory, recursive: true);
        }
    }

    private static AniListMetadataProvider CreateAniList(
        HttpMessageHandler handler,
        MetadataCache cache,
        AppSettings settings,
        JikanMetadataProvider jikan) =>
        new(
            new MediaMatchHttpClient(
                new HttpClient(handler),
                NullLogger<MediaMatchHttpClient>.Instance,
                0),
            cache,
            Config,
            settings,
            jikan,
            NullLogger<AniListMetadataProvider>.Instance);

    private static JikanMetadataProvider CreateJikan(
        HttpMessageHandler handler,
        MetadataCache cache,
        AppSettings settings) =>
        new(
            new MediaMatchHttpClient(
                new HttpClient(handler),
                NullLogger<MediaMatchHttpClient>.Instance,
                0),
            cache,
            Config,
            settings,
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

    private static HttpResponseMessage Json(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                content,
                Encoding.UTF8,
                "application/json")
        };
}
