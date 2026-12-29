using System.Net;
using System.Reflection;
using System.Text;
using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Application.Tests.Pipeline;

public sealed class AnimeProviderReentrancyTests
{
    private static readonly ApiConfiguration Config = new()
    {
        AniListBaseUrl = "https://graphql.anilist.test",
        JikanBaseUrl = "https://api.jikan.test/v4",
        CacheTtlMinutes = 60
    };

    [Fact]
    public async Task AniList_SearchAsyncSeasonWalk_WithOneCacheStripe_CompletesWithoutDeadlock()
    {
        var cacheDirectory = CreateCacheDirectory();
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = CreateCacheWithEntryLockCount(
            memoryCache,
            cacheDirectory,
            entryLockCount: 1);
        var aniListRequests = 0;
        var aniListHandler = MockHandler((request, _) =>
        {
            aniListRequests++;
            var body = request.Content?
                .ReadAsStringAsync()
                .GetAwaiter()
                .GetResult();
            if (body?.Contains("\"id\":200", StringComparison.Ordinal) == true ||
                body?.Contains("\"Id\":200", StringComparison.Ordinal) == true)
            {
                return Json(
                    """{"data":{"Media":{"id":200,"idMal":2001,"title":{"english":"Attack on Titan Season 2","romaji":"Shingeki no Kyojin Season 2"},"episodes":12,"format":"TV","status":"FINISHED","seasonYear":2017}}}""");
            }

            return Json(
                """{"data":{"Page":{"media":[{"id":100,"idMal":1001,"title":{"english":"Attack on Titan","romaji":"Shingeki no Kyojin"},"episodes":25,"format":"TV","status":"FINISHED","relations":{"edges":[{"relationType":"SEQUEL","node":{"id":200,"idMal":2001,"type":"ANIME","format":"TV","title":{"english":"Attack on Titan Season 2"}}}]}}]}}}""");
        });
        var jikan = CreateJikan(MockHandler((_, _) => Json("""{"data":[]}""")).Object, cache);
        var aniList = CreateAniList(aniListHandler.Object, cache, jikan);

        try
        {
            var candidatesTask = aniList.SearchAsync(
                new MediaSearchQuery("Attack on Titan", MediaKinds.Anime, Season: 2));
            var candidates = await candidatesTask.WaitAsync(TimeSpan.FromSeconds(60));

            candidates.Should().ContainSingle();
            aniListRequests.Should().Be(2);
        }
        finally
        {
            DeleteCacheDirectory(cacheDirectory);
        }
    }

    [Theory]
    [InlineData(
        "Kaguya-sama Love Is War S02E05.mkv",
        "Kaguya-sama: Love Is War Season 2",
        "Kaguya-sama: Love Is War Season 2",
        "Kaguya-sama")]
    [InlineData(
        "Re:Zero S02E05.mkv",
        "Re:Zero 2nd Season",
        "Re:Zero - Starting Life in Another World",
        "Re:Zero")]
    public async Task MatchingPipeline_SeparatorAliases_AreApplyReadyAtPointNineFive(
        string fileName,
        string englishTitle,
        string seasonTitle,
        string synonym)
    {
        var cacheDirectory = CreateCacheDirectory();
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: cacheDirectory);
        var malId = fileName.StartsWith("Kaguya", StringComparison.Ordinal) ? 37999L : 39517L;
        var episodesRequestCount = 0;
        var searchRequestCount = 0;
        var jikanHandler = MockHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/episodes", StringComparison.Ordinal))
            {
                episodesRequestCount++;
                return Json(
                    """{"pagination":{"has_next_page":false,"last_visible_page":1},"data":[{"mal_id":5,"title":"Episode Five","aired":"2021-05-13"}]}""");
            }

            if (path.Contains("/anime/", StringComparison.Ordinal) &&
                !path.EndsWith("/anime", StringComparison.Ordinal))
            {
                return Json(
                    $"{{\"data\":{{\"mal_id\":{malId},\"title\":\"{seasonTitle}\",\"title_english\":\"{englishTitle}\",\"title_synonyms\":[\"{synonym}\"],\"episodes\":12,\"status\":\"Finished Airing\",\"year\":2021}}}}");
            }

            searchRequestCount++;
            return Json(
                $"{{\"data\":[{{\"mal_id\":{malId},\"title\":\"{seasonTitle}\",\"title_english\":\"{englishTitle}\",\"title_synonyms\":[\"{synonym}\"],\"episodes\":12,\"status\":\"Finished Airing\",\"year\":2021}}]}}");
        });
        var settings = new AppSettings { EnableOpportunisticMode = false };
        var jikan = CreateJikan(jikanHandler.Object, cache, settings);
        var aniListHandler = MockHandler((_, _) =>
            Json("""{"data":{"Page":{"media":[]}}}"""));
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
            var result = await pipeline.ProcessAsync(
                $@"C:\media\{fileName}",
                new MatchingOptions(MediaType.Anime, datasource: "jikan"))
                .WaitAsync(TimeSpan.FromSeconds(60));

            result.IsMatch.Should().BeTrue();
            result.IsApplyReady.Should().BeTrue();
            result.Confidence.Should().BeGreaterThanOrEqualTo(0.95f);
            searchRequestCount.Should().BeGreaterThan(0);

            var candidates = await jikan.SearchAsync(
                new MediaSearchQuery(
                    englishTitle.Split(':')[0].Trim(),
                    MediaKinds.Anime,
                    Season: 2))
                .WaitAsync(TimeSpan.FromSeconds(60));
            candidates.Should().NotBeEmpty();
            candidates.SelectMany(candidate => candidate.Aliases ?? [])
                .Should().NotContain(alias => alias.Contains('$'));
            episodesRequestCount.Should().BeGreaterThan(0);
        }
        finally
        {
            DeleteCacheDirectory(cacheDirectory);
        }
    }

    [Fact]
    public async Task MatchingPipeline_AniListSeasonDashForm_IsApplyReady()
    {
        var cacheDirectory = CreateCacheDirectory();
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: cacheDirectory);
        var aniListRequests = 0;
        var aniListHandler = MockHandler((_, _) =>
        {
            aniListRequests++;
            return Json(
                """{"data":{"Page":{"media":[{"id":200,"idMal":2001,"title":{"english":"Attack on Titan Season 2","romaji":"Shingeki no Kyojin Season 2"},"synonyms":["Attack on Titan"],"episodes":12,"format":"TV","status":"FINISHED","seasonYear":2017}]}}}""");
        });
        var jikanHandler = MockHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(
                "/episodes",
                StringComparison.Ordinal))
            {
                return Json(
                    """{"pagination":{"has_next_page":false,"last_visible_page":1},"data":[{"mal_id":5,"title":"Historia","aired":"2017-05-13"}]}""");
            }

            return Json(
                """{"data":{"mal_id":2001,"title":"Shingeki no Kyojin Season 2","title_english":"Attack on Titan Season 2","title_synonyms":["Attack on Titan 2"],"episodes":12,"status":"Finished Airing","year":2017}}""");
        });
        var settings = new AppSettings { EnableOpportunisticMode = false };
        var jikan = CreateJikan(jikanHandler.Object, cache, settings);
        var aniList = CreateAniList(
            aniListHandler.Object,
            cache,
            settings,
            jikan);
        var registry = new MediaProviderRegistry([aniList, jikan]);
        var pipeline = new MatchingPipeline(
            [aniList],
            [],
            appSettings: settings,
            providerRegistry: registry,
            tieredResolver: new TieredMetadataResolver(
                registry,
                new ResolvedIdentityCache(cache),
                []));

        try
        {
            var result = await pipeline.ProcessAsync(
                @"C:\media\Attack on Titan Season 2 - 05.mkv",
                new MatchingOptions(
                    MediaType.Anime,
                    datasource: "anilist"))
                .WaitAsync(TimeSpan.FromSeconds(60));

            result.IsMatch.Should().BeTrue();
            result.IsApplyReady.Should().BeTrue();
            result.Episode.Should().NotBeNull();
            result.Episode!.Season.Should().Be(2);
            result.Episode.EpisodeNumber.Should().Be(5);
            result.Episode.SeriesName.Should().Be("Attack on Titan Season 2");
            aniListRequests.Should().Be(1);
        }
        finally
        {
            DeleteCacheDirectory(cacheDirectory);
        }
    }

    [Fact]
    public async Task Jikan_GetEpisodesAsync_LastPageFalse_IsCompleteAndCached()
    {
        var cacheDirectory = CreateCacheDirectory();
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: cacheDirectory);
        var detailsRequestCount = 0;
        var episodeRequestCount = 0;
        var jikanHandler = MockHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/episodes", StringComparison.Ordinal))
            {
                episodeRequestCount++;
                if (request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal))
                {
                    return Json(
                        """{"pagination":{"has_next_page":false,"last_visible_page":2},"data":[{"mal_id":2,"title":"Episode Two","aired":"2021-05-20"}]}""");
                }

                return Json(
                    """{"pagination":{"has_next_page":true,"last_visible_page":2},"data":[{"mal_id":1,"title":"Episode One","aired":"2021-05-13"}]}""");
            }

            detailsRequestCount++;
            return Json(
                """{"data":{"mal_id":30307,"title":"Kaguya-sama wa Kokurasetai","title_english":"Kaguya-sama: Love Is War","episodes":null,"status":"Finished Airing","year":2019}}""");
        });
        var jikan = CreateJikan(jikanHandler.Object, cache);

        try
        {
            var first = await jikan.GetEpisodesAsync(
                    "30307@2",
                    SortOrder.Airdate)
                .WaitAsync(TimeSpan.FromSeconds(60));
            var firstRequestCounts = (detailsRequestCount, episodeRequestCount);
            var second = await jikan.GetEpisodesAsync(
                    "30307@2",
                    SortOrder.Airdate)
                .WaitAsync(TimeSpan.FromSeconds(60));

            first.Should().HaveCount(2);
            second.Should().BeEquivalentTo(first);
            detailsRequestCount.Should().Be(firstRequestCounts.detailsRequestCount);
            episodeRequestCount.Should().Be(firstRequestCounts.episodeRequestCount);
            episodeRequestCount.Should().Be(2);
        }
        finally
        {
            DeleteCacheDirectory(cacheDirectory);
        }
    }

    private static AniListMetadataProvider CreateAniList(
        HttpMessageHandler handler,
        MetadataCache cache,
        JikanMetadataProvider jikan)
    {
        var settings = new AppSettings();
        return CreateAniList(handler, cache, settings, jikan);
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
        AppSettings? settings = null) =>
        new(
            new MediaMatchHttpClient(
                new HttpClient(handler),
                NullLogger<MediaMatchHttpClient>.Instance,
                0),
            cache,
            Config,
            settings ?? new AppSettings(),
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

    private static MetadataCache CreateCacheWithEntryLockCount(
        IMemoryCache memoryCache,
        string cacheDirectory,
        int entryLockCount)
    {
        var constructor = typeof(MetadataCache).GetConstructors(
            BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(candidate =>
                candidate.GetParameters().Length == 7 &&
                candidate.GetParameters()[6].ParameterType == typeof(int));
        return (MetadataCache)constructor.Invoke(
            [
                memoryCache,
                60,
                cacheDirectory,
                NullLogger<MetadataCache>.Instance,
                null,
                null,
                entryLockCount
            ]);
    }

    private static string CreateCacheDirectory() =>
        Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "AnimeProviderReentrancyTests",
            Guid.NewGuid().ToString("N"));

    private static void DeleteCacheDirectory(string cacheDirectory)
    {
        if (!Directory.Exists(cacheDirectory))
            return;

        try
        {
            Directory.Delete(cacheDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A timed-out cache factory may still be unwinding. The temp
            // directory is not in the application profile.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup for a still-active timed-out operation.
        }
    }
}
