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

public sealed class JikanCompletenessAndSeasonPipelineTests
{
    private static readonly ApiConfiguration Config = new()
    {
        AniListBaseUrl = "https://graphql.anilist.test",
        JikanBaseUrl = "https://api.jikan.test/v4",
        CacheTtlMinutes = 60
    };

    [Fact]
    public async Task MatchingPipeline_JikanSeasonTwoAttackOnTitan_MatchesApplyReadyAndMonsterIsNoMatch()
    {
        var cacheDirectory = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "JikanCompletenessAndSeasonPipelineTests",
            Guid.NewGuid().ToString("N"));
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: cacheDirectory);
        var aniListRequests = 0;
        var aniListHandler = MockHandler((_, _) =>
        {
            aniListRequests++;
            return Json("""{"data":{"Page":{"media":[]}}}""");
        });
        var jikanRequests = 0;
        var jikanHandler = MockHandler((request, _) =>
        {
            jikanRequests++;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/anime/25777", StringComparison.Ordinal))
            {
                return Json(
                    """{"data":{"mal_id":25777,"title":"Shingeki no Kyojin Season 2","title_english":"Attack on Titan Season 2","title_synonyms":["Attack on Titan 2"],"episodes":12,"status":"Finished Airing","year":2017}}""");
            }

            if (path.EndsWith("/episodes", StringComparison.Ordinal))
            {
                return Json(
                    """{"pagination":{"has_next_page":false,"last_visible_page":1},"data":[{"mal_id":5,"title":"Historia","aired":"2017-05-13"}]}""");
            }

            var query = request.RequestUri.Query;
            if (query.Contains("Monster", StringComparison.OrdinalIgnoreCase))
            {
                return Json(
                    """{"data":[{"mal_id":30307,"title":"Monster Musume no Iru Nichijou","title_english":"Monster Musume: Everyday Life with Monster Girls","title_synonyms":["Monster Musume"],"episodes":12,"status":"Finished Airing","year":2015}]}""");
            }

            return Json(
                """{"data":[{"mal_id":25777,"title":"Shingeki no Kyojin Season 2","title_english":"Attack on Titan Season 2","title_synonyms":["Attack on Titan 2","Shingeki no Kyojin"],"episodes":12,"status":"Finished Airing","year":2017}]}""");
        });
        var settings = new AppSettings { EnableOpportunisticMode = false };
        var jikan = CreateJikan(jikanHandler.Object, cache, settings);
        var aniList = CreateAniList(aniListHandler.Object, cache, settings, jikan);
        var registry = new MediaProviderRegistry([aniList, jikan]);
        var pipeline = new MatchingPipeline(
            [jikan],
            [],
            appSettings: settings,
            providerRegistry: registry,
            tieredResolver: new TieredMetadataResolver(
                registry,
                new ResolvedIdentityCache(cache),
                []));

        try
        {
            var positive = await pipeline.ProcessAsync(
                @"C:\media\Attack on Titan S02E05.mkv",
                new MatchingOptions(
                    MediaType.Anime,
                    datasource: "jikan"));
            var negative = await pipeline.ProcessAsync(
                @"C:\media\Monster - 05.mkv",
                new MatchingOptions(
                    MediaType.Anime,
                    datasource: "jikan"));

            positive.IsMatch.Should().BeTrue();
            positive.IsApplyReady.Should().BeTrue();
            positive.Episode.Should().NotBeNull();
            positive.Episode!.Season.Should().Be(2);
            positive.Episode.EpisodeNumber.Should().Be(5);
            positive.Episode.SeriesName.Should().BeOneOf(
                "Shingeki no Kyojin Season 2",
                "Attack on Titan Season 2");
            negative.IsMatch.Should().BeFalse();
            aniListRequests.Should().Be(0);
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
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
}
