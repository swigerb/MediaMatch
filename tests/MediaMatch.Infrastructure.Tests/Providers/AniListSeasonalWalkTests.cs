using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Tests.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class AniListSeasonalWalkTests
{
    private static readonly ApiConfiguration _config = new()
    {
        AniListBaseUrl = "https://graphql.anilist.test",
        JikanBaseUrl = "https://api.jikan.test/v4",
        CacheTtlMinutes = 60
    };

    [Fact]
    public async Task AniList_SearchAsync_SeasonalSequelWalk_IgnoresNonSequelRelations()
    {
        var graphQl = HandlerByRequest(body =>
        {
            if (body.Contains("\"id\":101") || body.Contains("\"Id\":101"))
                return Json(HttpStatusCode.OK, """
                {"data":{"Media":{"id":101,"idMal":1001,"title":{"english":"Relation Chain Prequel"},"seasonYear":2024,"episodes":12,"format":"TV","status":"FINISHED"}}}
                """);
            if (body.Contains("\"id\":200") || body.Contains("\"Id\":200"))
                return Json(HttpStatusCode.OK, """
                {"data":{"Media":{"id":200,"idMal":2000,"title":{"english":"Relation Chain Season 2"},"seasonYear":2025,"episodes":12,"format":"TV","status":"FINISHED"}}}
                """);
            return Json(HttpStatusCode.OK, """
                {"data":{"Page":{"media":[{"id":100,"idMal":1000,"title":{"english":"Relation Chain"},"format":"TV","relations":{"edges":[
                  {"relationType":"PREQUEL","node":{"id":101,"idMal":1001,"type":"ANIME","format":"TV","title":{"english":"Relation Chain"}}},
                  {"relationType":"SIDE_STORY","node":{"id":102,"idMal":1002,"type":"ANIME","format":"TV","title":{"english":"Relation Chain Side Story"}}},
                  {"relationType":"ALTERNATIVE","node":{"id":103,"idMal":1003,"type":"ANIME","format":"TV","title":{"english":"Relation Chain Alternative"}}},
                  {"relationType":"SEQUEL","node":{"id":200,"idMal":2000,"type":"ANIME","format":"TV","title":{"english":"Relation Chain Season 2"}}}
                ]}}]}}}
                """);
        });
        var result = await ResolveAndAssertEpisodeAsync(
            graphQl.Object,
            season: 2,
            malId: 2000,
            expectedAniListId: "200",
            episodeNumber: 7,
            episodeTitle: "The Correct Sequel");

        result.Title.Should().Be("Relation Chain");
    }

    [Fact]
    public async Task AniList_SearchAsync_SeasonalSequelWalk_SkipsNonTvFormatsAndFollowsTvShort()
    {
        var graphQl = HandlerByRequest(body =>
        {
            if (body.Contains("\"id\":501") || body.Contains("\"Id\":501"))
                return Json(HttpStatusCode.OK, """
                {"data":{"Media":{"id":501,"idMal":5001,"title":{"english":"Format Chain Movie"},"seasonYear":2025,"episodes":1,"format":"MOVIE","status":"FINISHED"}}}
                """);
            if (body.Contains("\"id\":505") || body.Contains("\"Id\":505"))
                return Json(HttpStatusCode.OK, """
                {"data":{"Media":{"id":505,"idMal":5005,"title":{"english":"Format Chain Season 2"},"seasonYear":2025,"episodes":12,"format":"TV_SHORT","status":"FINISHED"}}}
                """);
            return Json(HttpStatusCode.OK, """
                {"data":{"Page":{"media":[{"id":500,"idMal":5000,"title":{"english":"Format Chain"},"format":"TV","relations":{"edges":[
                  {"relationType":"SEQUEL","node":{"id":501,"idMal":5001,"type":"ANIME","format":"MOVIE","title":{"english":"Format Chain Movie"}}},
                  {"relationType":"SEQUEL","node":{"id":502,"idMal":5002,"type":"ANIME","format":"OVA","title":{"english":"Format Chain OVA"}}},
                  {"relationType":"SEQUEL","node":{"id":503,"idMal":5003,"type":"ANIME","format":"ONA","title":{"english":"Format Chain ONA"}}},
                  {"relationType":"SEQUEL","node":{"id":504,"idMal":5004,"type":"ANIME","format":"SPECIAL","title":{"english":"Format Chain Special"}}},
                  {"relationType":"SEQUEL","node":{"id":505,"idMal":5005,"type":"ANIME","format":"TV_SHORT","title":{"english":"Format Chain Season 2"}}}
                ]}}]}}}
                """);
        });

        await ResolveAndAssertEpisodeAsync(
            graphQl.Object,
            season: 2,
            malId: 5005,
            expectedAniListId: "505",
            episodeNumber: 8,
            episodeTitle: "Short Form Sequel");
    }

    [Fact]
    public async Task AniList_SearchAsync_SeasonalSequelWalk_ReachesSeasonThreeThroughTwoHops()
    {
        var graphQl = HandlerSequence(new[]
        {
            Json(HttpStatusCode.OK, """
                {"data":{"Page":{"media":[{"id":600,"idMal":6000,"title":{"english":"Three Season Tale"},"format":"TV","relations":{"edges":[
                  {"relationType":"SEQUEL","node":{"id":601,"idMal":6001,"type":"ANIME","format":"TV","title":{"english":"Three Season Tale Season 2"}}}
                ]}}]}}}
                """),
            Json(HttpStatusCode.OK, """
                {"data":{"Media":{"id":601,"idMal":6001,"title":{"english":"Three Season Tale Season 2"},"seasonYear":2024,"episodes":12,"format":"TV","status":"FINISHED","relations":{"edges":[
                  {"relationType":"SEQUEL","node":{"id":602,"idMal":6002,"type":"ANIME","format":"TV_SHORT","title":{"english":"Three Season Tale Season 3"}}}
                ]}}}}
                """),
            Json(HttpStatusCode.OK, """
                {"data":{"Media":{"id":602,"idMal":6002,"title":{"english":"Three Season Tale Season 3"},"seasonYear":2025,"episodes":12,"format":"TV_SHORT","status":"FINISHED"}}}
                """)
        });

        await ResolveAndAssertEpisodeAsync(
            graphQl.Object,
            season: 3,
            malId: 6002,
            expectedAniListId: "602",
            episodeNumber: 9,
            episodeTitle: "Third Season Finale");
    }

    [Fact]
    public async Task AniList_SearchAsync_ExplicitSecondSeasonTitle_ReturnsMatchingEntry()
    {
        var graphQl = Handler(
            HttpStatusCode.OK,
            """
            {"data":{"Page":{"media":[
              {"id":700,"idMal":7000,"title":{"english":"Explicit 2nd Season"},"format":"TV"}
            ]}}}
            """);

        var candidate = await ResolveAndAssertEpisodeAsync(
            graphQl.Object,
            season: 2,
            malId: 7000,
            expectedAniListId: "700",
            episodeNumber: 4,
            episodeTitle: "Explicit Second Season Episode");

        candidate.Title.Should().Be("Explicit 2nd Season");
    }

    [Fact]
    public async Task AniList_SearchAsync_MissingSeason_ReturnsNoFabricatedMatch()
    {
        var graphQl = Handler(
            HttpStatusCode.OK,
            """
            {"data":{"Page":{"media":[
              {"id":800,"idMal":8000,"title":{"english":"Only One Season"},"format":"TV","relations":{"edges":[]}}
            ]}}}
            """);

        var candidates = await CreateAniList(graphQl.Object, new AppSettings())
            .SearchAsync(new MediaSearchQuery(
                "Only One",
                MediaKinds.Anime,
                Season: 4,
                Episode: 1));

        candidates.Should().BeEmpty();
    }

    private static async Task<MediaCandidate> ResolveAndAssertEpisodeAsync(
        HttpMessageHandler graphQlHandler,
        int season,
        long malId,
        string expectedAniListId,
        int episodeNumber,
        string episodeTitle)
    {
        var jikanCall = 0;
        var jikan = HandlerSequence(() => jikanCall++ switch
        {
            0 => Json(
                HttpStatusCode.OK,
                $"{{\"data\":{{\"mal_id\":{malId},\"title\":\"Season Entry\",\"status\":\"Finished Airing\",\"episodes\":12,\"year\":2025}}}}"),
            _ => Json(
                HttpStatusCode.OK,
                $"{{\"pagination\":{{\"has_next_page\":false}},\"data\":[{{\"mal_id\":{episodeNumber},\"title\":\"{episodeTitle}\",\"aired\":\"2025-01-01\"}}]}}")
        });
        var settings = new AppSettings();
        var provider = CreateAniList(
            graphQlHandler,
            settings,
            jikan.Object);

        var candidates = await provider.SearchAsync(new MediaSearchQuery(
            "Season Entry",
            MediaKinds.Anime,
            Season: season,
            Episode: episodeNumber));

        candidates.Should().ContainSingle();
        candidates[0].ExternalIds.AniListId.Should().Be(expectedAniListId);

        var episodes = await provider.GetEpisodesAsync(candidates[0].ProviderSeriesId!);
        episodes.Should().ContainSingle();
        episodes[0].EpisodeNumber.Should().Be(episodeNumber);
        episodes[0].Title.Should().Be(episodeTitle);
        episodes[0].Season.Should().Be(season);

        jikanCall.Should().Be(2);
        return candidates[0];
    }

    private static AniListMetadataProvider CreateAniList(
        HttpMessageHandler graphQlHandler,
        AppSettings settings,
        HttpMessageHandler? jikanHandler = null)
    {
        var http = new MediaMatchHttpClient(
            new HttpClient(graphQlHandler),
            NullLogger<MediaMatchHttpClient>.Instance,
            0);
        var jikanHttp = jikanHandler is null
            ? null
            : new JikanMetadataProvider(
                new MediaMatchHttpClient(
                    new HttpClient(jikanHandler),
                    NullLogger<MediaMatchHttpClient>.Instance,
                    0),
                MetadataCacheTestFactory.Create(),
                _config,
                settings,
                NullLogger<JikanMetadataProvider>.Instance);
        return new AniListMetadataProvider(
            http,
            MetadataCacheTestFactory.Create(),
            _config,
            settings,
            jikanHttp ?? CreateJikan(
                Handler(HttpStatusCode.OK, """{"data":[]}""").Object,
                settings),
            NullLogger<AniListMetadataProvider>.Instance);
    }

    private static JikanMetadataProvider CreateJikan(
        HttpMessageHandler handler,
        AppSettings settings)
    {
        var http = new MediaMatchHttpClient(
            new HttpClient(handler),
            NullLogger<MediaMatchHttpClient>.Instance,
            0);
        return new JikanMetadataProvider(
            http,
            MetadataCacheTestFactory.Create(),
            _config,
            settings,
            NullLogger<JikanMetadataProvider>.Instance);
    }

    private static Mock<HttpMessageHandler> Handler(
        HttpStatusCode status,
        string content) =>
        HandlerSequence(() => Json(status, content));

    private static Mock<HttpMessageHandler> HandlerByRequest(
        Func<string, HttpResponseMessage> response)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                var body = request.Content?
                    .ReadAsStringAsync()
                    .GetAwaiter()
                    .GetResult() ?? string.Empty;
                return response(body);
            });
        return handler;
    }

    private static Mock<HttpMessageHandler> HandlerSequence(
        Func<HttpResponseMessage> response)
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

    private static Mock<HttpMessageHandler> HandlerSequence(
        IReadOnlyList<HttpResponseMessage> responses)
    {
        var call = 0;
        return HandlerSequence(() =>
            responses[Math.Min(call++, responses.Count - 1)]);
    }

    private static HttpResponseMessage Json(
        HttpStatusCode status,
        string content) =>
        new(status)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
}
