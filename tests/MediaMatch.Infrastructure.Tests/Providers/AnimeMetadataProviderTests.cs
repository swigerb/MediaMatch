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

public sealed class AnimeMetadataProviderTests
{
    private static readonly ApiConfiguration _config = new()
    {
        AniListBaseUrl = "https://graphql.anilist.test",
        JikanBaseUrl = "https://api.jikan.test/v4",
        CacheTtlMinutes = 60
    };

    [Theory]
    [InlineData(AnimeTitleLanguage.English, "Cowboy Bebop")]
    [InlineData(AnimeTitleLanguage.Romaji, "Kauboi Bibappu")]
    public async Task AniList_SearchAsync_TitlePreference_UsesRequestedTitle(
        AnimeTitleLanguage preference,
        string expectedTitle)
    {
        const string json = """
            {
              "data": {
                "Page": {
                  "media": [
                    {
                      "id": 1,
                      "idMal": 1,
                      "title": {
                        "english": "Cowboy Bebop",
                        "romaji": "Kauboi Bibappu",
                        "native": "カウボーイビバップ"
                      },
                      "synonyms": ["Cowboy Bebop TV", "Bebop"],
                      "seasonYear": 1998,
                      "episodes": 26,
                      "format": "TV",
                      "status": "FINISHED",
                      "countryOfOrigin": "JP",
                      "studios": {"nodes": [{"name": "Sunrise"}]},
                      "description": "<b>Space bounty hunters.</b>"
                    }
                  ]
                }
              }
            }
            """;
        var handler = Handler(HttpStatusCode.OK, json);
        var anilist = CreateAniList(handler.Object, new AppSettings
        {
            AnimeTitleLanguage = preference
        });

        var candidates = await anilist.SearchAsync(
            new MediaSearchQuery("Cowboy Bebop", MediaKinds.Anime));

        candidates.Should().ContainSingle();
        candidates[0].Title.Should().Be(expectedTitle);
        candidates[0].ShortOverview.Should().Be("Space bounty hunters.");
        candidates[0].ExternalIds.Should().Be(
            new ExternalIds(AniListId: "1", MalId: "1"));
        candidates[0].Aliases.Should().Contain(["Cowboy Bebop TV", "Bebop"]);
        candidates[0].Aliases.Should().NotContain("Cowboy Bebop TV Bebop");
        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(request =>
                request.Method == HttpMethod.Post &&
                request.RequestUri!.AbsoluteUri.TrimEnd('/') == _config.AniListBaseUrl),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task AniList_SearchAsync_EnglishMissingAndRomajiPreference_FallsBack()
    {
        const string json = """
            {
              "data": {
                "Page": {
                  "media": [
                    {
                      "id": 9,
                      "idMal": 9,
                      "title": {"english": null, "romaji": "Boku no Hero", "native": "僕のヒーロー"},
                      "format": "TV"
                    }
                  ]
                }
              }
            }
            """;
        var provider = CreateAniList(
            Handler(HttpStatusCode.OK, json).Object,
            new AppSettings { AnimeTitleLanguage = AnimeTitleLanguage.English });

        var candidates = await provider.SearchAsync(
            new MediaSearchQuery("Boku no Hero", MediaKinds.Anime));

        candidates.Should().ContainSingle()
            .Which.Title.Should().Be("Boku no Hero");
    }

    [Fact]
    public async Task Jikan_SearchAsync_RomajiPreference_UsesDefaultTitle()
    {
        const string json = """
            {
              "data": [
                {
                  "mal_id": 1,
                  "title": "Kauboi Bibappu",
                  "title_english": "Cowboy Bebop",
                  "title_japanese": "カウボーイビバップ",
                  "year": 1998,
                  "status": "Finished Airing"
                }
              ]
            }
            """;
        var provider = CreateJikan(
            Handler(HttpStatusCode.OK, json).Object,
            new AppSettings { AnimeTitleLanguage = AnimeTitleLanguage.Romaji });

        var candidates = await provider.SearchAsync(
            new MediaSearchQuery("Cowboy Bebop", MediaKinds.Anime));

        candidates.Should().ContainSingle()
            .Which.Title.Should().Be("Kauboi Bibappu");
    }

    [Fact]
    public async Task Jikan_SearchAsync_SeasonedProviderTitle_RemainsProviderSupplied()
    {
        const string json = """
            {
              "data": [
                {
                  "mal_id": 30308,
                  "title": "Monster Musume Season 2",
                  "title_english": "Everyday Life with Monster Girls Season 2",
                  "title_synonyms": ["MonMusu 2"],
                  "titles": [{"type": "Synonym", "title": "Monster Girls 2"}],
                  "year": 2026
                }
              ]
            }
            """;
        var provider = CreateJikan(
            Handler(HttpStatusCode.OK, json).Object,
            new AppSettings());

        var candidate = (await provider.SearchAsync(
                new MediaSearchQuery(
                    "Filename Query",
                    MediaKinds.Anime,
                    Season: 2)))
            .Should()
            .ContainSingle()
            .Which;

        candidate.Title.Should().Be("Everyday Life with Monster Girls Season 2");
        candidate.Aliases.Should().Contain(
            "Monster Musume Season 2",
            "Everyday Life with Monster Girls Season 2",
            "Monster Musume",
            "Everyday Life with Monster Girls",
            "MonMusu 2",
            "Monster Girls 2");
        candidate.Aliases.Should().NotContain("Filename Query");
    }

    [Theory]
    [InlineData("Attack on Titan Season 2", 2, "Attack on Titan")]
    [InlineData("Attack on Titan 2nd Season", 2, "Attack on Titan")]
    [InlineData("Attack on Titan Part 2", 2, "Attack on Titan")]
    [InlineData("Attack on Titan", 1, "Attack on Titan")]
    public void AnimeMetadataSupport_StripSeason_RecognizesSupportedMarkers(
        string title,
        int season,
        string expected)
    {
        AnimeMetadataSupport.GetSeason(title).Should().Be(season);
        AnimeMetadataSupport.StripSeason(title).Should().Be(expected);
    }

    [Theory]
    [InlineData("Kaguya-sama: Love is War Season 2", "Kaguya-sama: Love is War")]
    [InlineData("Re:Zero — Starting Life in Another World 2nd Season", "Re:Zero — Starting Life in Another World")]
    [InlineData("Alpha - Beta: Gamma — Delta Part 2", "Alpha - Beta: Gamma — Delta")]
    public void AnimeMetadataSupport_StripSeason_PreservesMixedSeparators(
        string title,
        string expected)
    {
        var stripped = AnimeMetadataSupport.StripSeason(title);

        stripped.Should().Be(expected);
        stripped.Should().NotContain("$");
    }

    [Theory]
    [InlineData("""{"errors":[{"message":"query failed"}]}""")]
    [InlineData("""{"data":""")]
    public async Task AniList_SearchAsync_InvalidGraphQLResponse_ReturnsEmpty(string json)
    {
        var provider = CreateAniList(
            Handler(HttpStatusCode.OK, json).Object,
            new AppSettings());

        var candidates = await provider.SearchAsync(
            new MediaSearchQuery("Broken", MediaKinds.Anime));

        candidates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"errors":[{"message":"query failed"}]}""")]
    [InlineData("""{"data":{"Page":{"media":[]}}}""")]
    [InlineData("""{"data":{"Page":{"media":[{"id":1,"title":{"romaji":"Partial Success"},"format":"TV"}]}},"errors":[{"message":"partial"}]}""")]
    public async Task AniList_SearchAsync_ErrorOrEmptyMedia_IsNotCached(string json)
    {
        var handler = Handler(HttpStatusCode.OK, json);
        var provider = CreateAniList(handler.Object, new AppSettings());
        var query = new MediaSearchQuery("Uncacheable", MediaKinds.Anime);

        (await provider.SearchAsync(query)).Should().BeEmpty();
        (await provider.SearchAsync(query)).Should().BeEmpty();

        handler.Protected().Verify(
            "SendAsync",
            Times.Exactly(2),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task AniList_SearchAndEpisodes_SeasonalSequel_EnrichesFromPaginatedJikan()
    {
        const string search = """
            {
              "data": {
                "Page": {
                  "media": [
                    {
                      "id": 100,
                      "idMal": 16498,
                      "title": {"english": "Attack on Titan", "romaji": "Shingeki no Kyojin"},
                      "format": "TV",
                      "relations": {
                        "edges": [
                          {
                            "relationType": "SEQUEL",
                            "node": {
                              "id": 200,
                              "idMal": 25777,
                              "type": "ANIME",
                              "format": "TV",
                              "title": {"english": "Attack on Titan Season 2"}
                            }
                          }
                        ]
                      }
                    }
                  ]
                }
              }
            }
            """;
        const string sequel = """
            {
              "data": {
                "Media": {
                  "id": 200,
                  "idMal": 25777,
                  "title": {"english": "Attack on Titan Season 2", "romaji": "Shingeki no Kyojin Season 2"},
                  "seasonYear": 2017,
                  "episodes": 12,
                  "format": "TV",
                  "status": "FINISHED",
                  "studios": {"nodes": [{"name": "WIT Studio"}]}
                }
              }
            }
            """;
        var graphQlCall = 0;
        var graphQl = HandlerSequence(
            () => graphQlCall++ == 0
                ? Json(HttpStatusCode.OK, search)
                : Json(HttpStatusCode.OK, sequel));
        var jikanCall = 0;
        var jikan = HandlerSequence(() => jikanCall++ switch
        {
            0 => Json(
                HttpStatusCode.OK,
                """{"data":{"mal_id":25777,"title":"Shingeki no Kyojin Season 2","title_english":"Attack on Titan Season 2","status":"Finished Airing","year":2017}}"""),
            1 => Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":true},"data":[{"mal_id":1,"title":"Beast Titan","aired":"2017-04-01"},{"mal_id":2,"title":"I'm Home","aired":"2017-04-08"}]}"""),
            _ => Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":false},"data":[{"mal_id":3,"title":"Southwestward","aired":"2017-04-15"}]}""")
        });
        var settings = new AppSettings();
        var jikanProvider = CreateJikan(jikan.Object, settings);
        var anilist = CreateAniList(graphQl.Object, settings, jikanProvider);

        var candidates = await anilist.SearchAsync(
            new MediaSearchQuery(
                "Attack on Titan",
                MediaKinds.Anime,
                Season: 2,
                Episode: 3));
        var episodes = await anilist.GetEpisodesAsync(candidates.Single().ProviderSeriesId!);

        candidates.Single().Title.Should().Be("Attack on Titan");
        candidates.Single().ExternalIds.Should().Be(
            new ExternalIds(AniListId: "200", MalId: "25777"));
        episodes.Should().HaveCount(3);
        episodes.Select(episode => episode.Season).Should().OnlyContain(season => season == 2);
        episodes.Single(episode => episode.EpisodeNumber == 3)
            .Title.Should().Be("Southwestward");
        graphQlCall.Should().Be(2);
        jikanCall.Should().Be(3);
    }

    [Fact]
    public async Task AniList_SearchAsync_ReusedSequelEntry_UsesCachedDetail()
    {
        const string search = """
            {
              "data": {
                "Page": {
                  "media": [
                    {
                      "id": 100,
                      "idMal": 16498,
                      "title": {"english": "Attack on Titan"},
                      "format": "TV",
                      "relations": {
                        "edges": [
                          {
                            "relationType": "SEQUEL",
                            "node": {
                              "id": 200,
                              "type": "ANIME",
                              "format": "TV",
                              "title": {"english": "Attack on Titan Season 2"}
                            }
                          }
                        ]
                      }
                    }
                  ]
                }
              }
            }
            """;
        const string detail = """
            {
              "data": {
                "Media": {
                  "id": 200,
                  "idMal": 25777,
                  "title": {"english": "Attack on Titan Season 2"},
                  "format": "TV",
                  "status": "FINISHED"
                }
              }
            }
            """;
        var call = 0;
        var graphQl = HandlerSequence(() => call++ switch
        {
            0 or 2 => Json(HttpStatusCode.OK, search),
            1 => Json(HttpStatusCode.OK, detail),
            _ => throw new InvalidOperationException("Unexpected cached detail request.")
        });
        var provider = CreateAniList(graphQl.Object, new AppSettings());

        var first = await provider.SearchAsync(
            new MediaSearchQuery("Attack on Titan", MediaKinds.Anime, Season: 2));
        var second = await provider.SearchAsync(
            new MediaSearchQuery("Shingeki no Kyojin", MediaKinds.Anime, Season: 2));

        first.Should().ContainSingle();
        second.Should().ContainSingle();
        call.Should().Be(3);
    }

    [Fact]
    public async Task AniList_SearchAsync_ExcessiveSeasonDepth_DoesNotWalkRelations()
    {
        const string search = """
            {
              "data": {
                "Page": {
                  "media": [
                    {
                      "id": 100,
                      "title": {"english": "Long Running Anime"},
                      "format": "TV",
                      "relations": {
                        "edges": [
                          {
                            "relationType": "SEQUEL",
                            "node": {
                              "id": 101,
                              "type": "ANIME",
                              "format": "TV"
                            }
                          }
                        ]
                      }
                    }
                  ]
                }
              }
            }
            """;
        var calls = 0;
        var handler = HandlerSequence(() =>
        {
            calls++;
            return Json(HttpStatusCode.OK, search);
        });
        var provider = CreateAniList(handler.Object, new AppSettings());

        var candidates = await provider.SearchAsync(
            new MediaSearchQuery(
                "Long Running Anime",
                MediaKinds.Anime,
                Season: 7));

        candidates.Should().BeEmpty();
        calls.Should().Be(1);
    }

    [Fact]
    public async Task Jikan_GetEpisodesAsync_AbsoluteNumber105_MapsEpisodeTitleAndRangeInput()
    {
        var call = 0;
        var handler = HandlerSequence(() => call++ switch
        {
            0 => Json(
                HttpStatusCode.OK,
                """{"data":{"mal_id":21,"title":"One Piece","status":"Currently Airing","episodes":1000}}"""),
            _ => Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":false},"data":[{"mal_id":105,"title":"Escape! The Marine Fortress and the Skyscrapers","aired":"2002-03-31"}]}""")
        });
        var provider = CreateJikan(handler.Object, new AppSettings());

        var episodes = await provider.GetEpisodesAsync("21@1", SortOrder.AbsoluteNumber);

        episodes.Should().ContainSingle();
        episodes[0].EpisodeNumber.Should().Be(105);
        episodes[0].AbsoluteNumber.Should().Be(105);
        episodes[0].Title.Should().Contain("Marine Fortress");
        call.Should().Be(2);
    }

    [Fact]
    public async Task Jikan_GetEpisodesAsync_AlwaysAdvertisedNextPage_StopsAtKnownCountLimit()
    {
        var call = 0;
        var handler = HandlerSequence(() => call++ switch
        {
            0 => Json(
                HttpStatusCode.OK,
                """{"data":{"mal_id":21,"title":"One Piece","status":"Currently Airing","episodes":1}}"""),
            _ => Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":true},"data":[{"mal_id":1,"title":"Pilot","aired":"2020-01-01"}]}""")
        });
        var provider = CreateJikan(handler.Object, new AppSettings());

        var episodes = await provider.GetEpisodesAsync("21@1");

        episodes.Should().ContainSingle();
        call.Should().Be(2);
    }

    [Fact]
    public async Task Jikan_GetEpisodesAsync_EmptyPage_StopsDespiteNextPageFlag()
    {
        var call = 0;
        var handler = HandlerSequence(() => call++ switch
        {
            0 => Json(
                HttpStatusCode.OK,
                """{"data":{"mal_id":21,"title":"One Piece","status":"Currently Airing"}}"""),
            _ => Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":true},"data":[]}""")
        });
        var provider = CreateJikan(handler.Object, new AppSettings());

        var episodes = await provider.GetEpisodesAsync("21@1");

        episodes.Should().BeEmpty();
        call.Should().Be(2);
    }

    [Fact]
    public async Task Jikan_GetEpisodesAsync_NonAdvancingLastVisiblePage_Stops()
    {
        var call = 0;
        var handler = HandlerSequence(() => call++ switch
        {
            0 => Json(
                HttpStatusCode.OK,
                """{"data":{"mal_id":21,"title":"One Piece","status":"Currently Airing"}}"""),
            _ => Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":true,"last_visible_page":1},"data":[{"mal_id":1,"title":"Pilot"}]}""")
        });
        var provider = CreateJikan(handler.Object, new AppSettings());

        var episodes = await provider.GetEpisodesAsync("21@1");

        episodes.Should().ContainSingle();
        call.Should().Be(2);
    }

    [Fact]
    public async Task Jikan_GetEpisodesAsync_TitleLanguageChange_UsesSeparateCacheEntry()
    {
        var call = 0;
        var handler = HandlerSequence(() => call++ switch
        {
            0 => Json(
                HttpStatusCode.OK,
                """{"data":{"mal_id":21,"title":"One Piece","title_english":"One Piece English","status":"Finished Airing"}}"""),
            _ => Json(
                HttpStatusCode.OK,
                """{"pagination":{"has_next_page":false},"data":[{"mal_id":1,"title":"Pilot"}]}""")
        });
        var settings = new AppSettings
        {
            AnimeTitleLanguage = AnimeTitleLanguage.English
        };
        var provider = CreateJikan(handler.Object, settings);

        var english = await provider.GetEpisodesAsync("21@1");
        settings.AnimeTitleLanguage = AnimeTitleLanguage.Romaji;
        var romaji = await provider.GetEpisodesAsync("21@1");

        english.Should().ContainSingle()
            .Which.SeriesName.Should().Be("One Piece English");
        romaji.Should().ContainSingle()
            .Which.SeriesName.Should().Be("One Piece");
        call.Should().Be(3);
    }

    [Fact]
    public async Task AniList_SearchAsync_Exhausted429_ReturnsEmpty()
    {
        var provider = CreateAniList(
            Handler(HttpStatusCode.TooManyRequests, """{}""").Object,
            new AppSettings());

        var candidates = await provider.SearchAsync(
            new MediaSearchQuery("Rate Limited", MediaKinds.Anime));

        candidates.Should().BeEmpty();
    }

    private static AniListMetadataProvider CreateAniList(
        HttpMessageHandler handler,
        AppSettings settings,
        JikanMetadataProvider? jikan = null)
    {
        var http = new MediaMatchHttpClient(
            new HttpClient(handler),
            NullLogger<MediaMatchHttpClient>.Instance,
            0);
        return new AniListMetadataProvider(
            http,
            MetadataCacheTestFactory.Create(),
            _config,
            settings,
            jikan ?? CreateJikan(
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

    private static HttpResponseMessage Json(
        HttpStatusCode status,
        string content) =>
        new(status)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
}
