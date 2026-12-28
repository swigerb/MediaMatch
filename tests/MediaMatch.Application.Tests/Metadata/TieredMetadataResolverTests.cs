using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Application.Tests.Metadata;

public sealed class TieredMetadataResolverTests
{
    public static TheoryData<MediaKinds, string[]> KindFallbackOrders =>
        new()
        {
            {
                MediaKinds.TvEpisode,
                ["tmdb", "tvdb", "tvmaze"]
            },
            {
                MediaKinds.Movie,
                ["tmdb", "omdb", "imdb-local", "wikidata"]
            },
            {
                MediaKinds.Anime,
                ["anidb", "tmdb", "tvdb", "anilist", "jikan"]
            }
        };

    public static TheoryData<string, Movie, float> MatchEvidenceParityCases =>
        new()
        {
            {
                "Example.2024.mkv",
                new Movie("Example", 2024, TmdbId: 1),
                0.97f
            },
            {
                "Example.mkv",
                new Movie("Example", 2024, TmdbId: 1),
                0.86f
            },
            {
                "The.M.mkv",
                new Movie("Them", 2024, TmdbId: 1),
                0f
            },
            {
                "Example.2024.mkv",
                new Movie("Example", 2023, TmdbId: 1),
                0f
            }
        };

    public static TheoryData<string, string, float> EpisodeMatchEvidenceParityCases =>
        new()
        {
            {
                "Example.S01E02.mkv",
                "Example",
                0.95f
            },
            {
                "The.M.S01E02.mkv",
                "Them",
                0f
            }
        };

    [Theory]
    [MemberData(nameof(MatchEvidenceParityCases))]
    public async Task MatchingPipeline_ProductionAdapter_PreservesLegacyAcceptanceAndConfidence(
        string fileName,
        Movie movie,
        float expectedConfidence)
    {
        var legacyProvider = new FixedMovieProvider(movie);
        var settings = new AppSettings { EnableOpportunisticMode = false };
        var legacyPipeline = new MatchingPipeline(
            [],
            [legacyProvider],
            appSettings: settings);
        var adapter = new LegacyMediaMetadataProviderAdapter(
            "wikidata",
            "Fixture",
            legacyProvider,
            null,
            ProviderAuthMode.Keyless,
            movieNativeIdType: ExternalIdType.Tmdb);
        var registry = new MediaProviderRegistry([adapter]);
        var resolver = new TieredMetadataResolver(
            registry,
            new RecordingCache(),
            []);
        var resolvedPipeline = new MatchingPipeline(
            [],
            [legacyProvider],
            appSettings: settings,
            providerRegistry: registry,
            tieredResolver: resolver);

        var legacy = await legacyPipeline.ProcessAsync(
            Path.Combine(@"C:\media", fileName));
        var resolved = await resolvedPipeline.ProcessAsync(
            Path.Combine(@"C:\media", fileName));

        resolved.IsMatch.Should().Be(legacy.IsMatch);
        resolved.IsApplyReady.Should().Be(legacy.IsApplyReady);
        resolved.Confidence.Should().BeApproximately(
            legacy.Confidence,
            0.0001f);
        resolved.Confidence.Should().BeApproximately(
            expectedConfidence,
            0.0001f);
        legacyProvider.DetailRequests.Should().Be(
            expectedConfidence > 0 ? 2 : 0);
    }

    [Theory]
    [MemberData(nameof(EpisodeMatchEvidenceParityCases))]
    public async Task MatchingPipeline_ProductionEpisodeAdapter_PreservesLegacyAcceptanceAndConfidence(
        string fileName,
        string seriesName,
        float expectedConfidence)
    {
        var legacyProvider = new FixedEpisodeProvider(seriesName);
        var settings = new AppSettings { EnableOpportunisticMode = false };
        var legacyPipeline = new MatchingPipeline(
            [legacyProvider],
            [],
            appSettings: settings);
        var adapter = new LegacyMediaMetadataProviderAdapter(
            "tvmaze",
            "Fixture",
            null,
            legacyProvider,
            ProviderAuthMode.Keyless,
            episodeNativeIdType: ExternalIdType.TvMaze);
        var registry = new MediaProviderRegistry([adapter]);
        var resolvedPipeline = new MatchingPipeline(
            [legacyProvider],
            [],
            appSettings: settings,
            providerRegistry: registry,
            tieredResolver: new TieredMetadataResolver(
                registry,
                new RecordingCache(),
                []));

        var legacy = await legacyPipeline.ProcessAsync(
            Path.Combine(@"C:\media", fileName));
        var resolved = await resolvedPipeline.ProcessAsync(
            Path.Combine(@"C:\media", fileName));

        resolved.IsMatch.Should().Be(legacy.IsMatch);
        resolved.IsApplyReady.Should().Be(legacy.IsApplyReady);
        resolved.Confidence.Should().BeApproximately(
            legacy.Confidence,
            0.0001f);
        resolved.Confidence.Should().BeApproximately(
            expectedConfidence,
            0.0001f);
        legacyProvider.DetailRequests.Should().Be(
            expectedConfidence > 0 ? 2 : 0);
    }

    [Fact]
    public async Task MatchingPipeline_WikidataCandidate_PropagatesExternalIdsToIdentity()
    {
        var ids = new ExternalIds(
            ImdbId: "tt0133093",
            WikidataId: "Q83495");
        var legacyProvider = new FixedMovieProvider(
            new Movie(
                "The Matrix",
                1999,
                ProviderId: "Q83495",
                ExternalIds: ids));
        var adapter = new LegacyMediaMetadataProviderAdapter(
            "wikidata",
            "Wikidata",
            legacyProvider,
            null,
            ProviderAuthMode.Keyless,
            movieNativeIdType: ExternalIdType.Wikidata);
        var registry = new MediaProviderRegistry([adapter]);
        var pipeline = new MatchingPipeline(
            [],
            [legacyProvider],
            providerRegistry: registry,
            tieredResolver: new TieredMetadataResolver(
                registry,
                new RecordingCache(),
                []));

        var result = await pipeline.ProcessAsync(
            @"C:\media\The.Matrix.1999.mkv");

        result.IsApplyReady.Should().BeTrue();
        result.Movie!.ExternalIds.Should().Be(ids);
        result.Candidates.Should().ContainSingle()
            .Which.ExternalIds.Should().Be(ids);
    }

    [Theory]
    [InlineData("Cowboy.Bebop.-.05.mkv", 5, null, MediaType.Anime)]
    [InlineData("One Piece - 105-106.mkv", 105, 106, MediaType.Anime)]
    public async Task MatchingPipeline_AnimeCandidate_ResolvesAbsoluteIdentityAndExternalIds(
        string fileName,
        int episodeNumber,
        int? endEpisode,
        MediaType mediaType)
    {
        var title = episodeNumber == 5 ? "Cowboy Bebop" : "One Piece";
        var ids = new ExternalIds(AniListId: "1", MalId: "21");
        var provider = new RecordingProvider(
            "anilist",
            MediaKinds.Anime,
            ProviderAuthMode.Keyless,
            [])
        {
            Results =
            [
                new MediaCandidate(
                    "1",
                    title,
                    MediaKinds.Anime,
                    ProviderSeriesId: "1:21:1",
                    Ids: ids,
                    ProviderSource: "anilist")
            ],
            Episodes = Enumerable
                .Range(
                    episodeNumber,
                    endEpisode.HasValue
                        ? endEpisode.Value - episodeNumber + 1
                        : 1)
                .Select(number => new Episode(
                    title,
                    1,
                    number,
                    $"Episode {number}",
                    AbsoluteNumber: number,
                    SeriesId: "1:21:1",
                    ExternalIds: ids))
                .ToList()
        };
        var registry = new MediaProviderRegistry([provider]);
        var pipeline = new MatchingPipeline(
            [],
            [],
            appSettings: new AppSettings { EnableOpportunisticMode = false },
            providerRegistry: registry,
            tieredResolver: new TieredMetadataResolver(
                registry,
                new RecordingCache(),
                []));

        var result = await pipeline.ProcessAsync(
            Path.Combine(@"C:\media", fileName),
            new MatchingOptions(mediaType));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.EpisodeNumber.Should().Be(episodeNumber);
        result.Episode.AbsoluteNumber.Should().Be(episodeNumber);
        result.EndEpisode.Should().Be(endEpisode);
        result.Candidates.Should().ContainSingle()
            .Which.ExternalIds.Should().Be(ids);
    }

    [Fact]
    public async Task MatchingPipeline_WikidataOriginalTitle_UsesMatchedTitleForApplyReadyIdentity()
    {
        const string searchResponse = """
            {
              "search": [
                { "id": "Q484048", "label": "Amelie", "aliases": [] }
              ]
            }
            """;
        const string entityResponse = """
            {
              "entities": {
                "Q484048": {
                  "labels": {
                    "en": { "language": "en", "value": "Amelie" }
                  },
                  "claims": {
                    "P31": [
                      { "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }
                    ],
                    "P577": [
                      { "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+2001-04-25T00:00:00Z", "precision": 11 } } } }
                    ],
                    "P1476": [
                      { "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "text": "Le Fabuleux Destin d'Amelie Poulain", "language": "fr" } } } }
                    ]
                  }
                }
              }
            }
            """;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
                CreateJsonResponse(
                    request.RequestUri!.Query.Contains(
                        "action=wbsearchentities",
                        StringComparison.Ordinal)
                        ? searchResponse
                        : entityResponse));
        using var httpClient = new HttpClient(handler.Object);
        var http = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Directory.CreateTempSubdirectory(
            "mediamatch_wikidata_pipeline_");
        try
        {
            var provider = new WikidataMovieProvider(
                http,
                new MetadataCache(
                    memory,
                    persistentCacheDirectory: cacheDirectory.FullName),
                new ApiConfiguration
                {
                    WikidataBaseUrl = "https://wikidata.test/w/api.php",
                    CacheTtlMinutes = 60
                },
                NullLogger<WikidataMovieProvider>.Instance);
            var registry = new MediaProviderRegistry([provider]);
            var pipeline = new MatchingPipeline(
                [],
                [provider],
                appSettings: new AppSettings { EnableOpportunisticMode = false },
                providerRegistry: registry,
                tieredResolver: new TieredMetadataResolver(
                    registry,
                    new RecordingCache(),
                    []));

            var result = await pipeline.ProcessAsync(
                @"C:\media\Le Fabuleux Destin d'Amelie Poulain (2001).mkv");

            result.IsMatch.Should().BeTrue();
            result.IsApplyReady.Should().BeTrue();
            result.Confidence.Should().BeApproximately(0.97f, 0.0001f);
            result.Movie.Should().NotBeNull()
                .And.Match<Movie>(movie =>
                    movie.Name == "Le Fabuleux Destin d'Amelie Poulain" &&
                    movie.Year == 2001);
        }
        finally
        {
            Directory.Delete(cacheDirectory.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task MatchingPipeline_EnrichmentConflict_SurfacesOnMatchResult()
    {
        var legacyProvider = new FixedMovieProvider(
            new Movie("Example", 2024, TmdbId: 10),
            new ExternalIds(TmdbId: "11"),
            "tmdb");
        var adapter = new LegacyMediaMetadataProviderAdapter(
            "tmdb",
            "Fixture",
            legacyProvider,
            null,
            ProviderAuthMode.ApiKey,
            movieNativeIdType: ExternalIdType.Tmdb);
        var registry = new MediaProviderRegistry([adapter]);
        var pipeline = new MatchingPipeline(
            [],
            [legacyProvider],
            providerRegistry: registry,
            tieredResolver: new TieredMetadataResolver(
                registry,
                new RecordingCache(),
                []));

        var result = await pipeline.ProcessAsync(
            @"C:\media\Example.2024.mkv");

        result.ExternalIdConflicts.Should().ContainSingle()
            .Which.Should().Be(new ExternalIdConflict(
                ExternalIdType.Tmdb,
                "10",
                "11"));
        result.Movie!.ExternalIds!.TmdbId.Should().Be("10");
    }

    [Fact]
    public async Task MatchingPipeline_NoCacheScope_BypassesResolvedIdentityReadsAndWrites()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Directory.CreateTempSubdirectory(
            "mediamatch_resolver_cache_");
        try
        {
            var metadataCache = new MetadataCache(
                memory,
                persistentCacheDirectory: cacheDirectory.FullName);
            var calls = new List<string>();
            var provider = new RecordingProvider(
                "wikidata",
                MediaKinds.Movie,
                ProviderAuthMode.Keyless,
                calls)
            {
                Results =
                [
                    new MediaCandidate(
                        "42",
                        "Example",
                        MediaKinds.Movie,
                        PremiereYear: 2024,
                        ProviderSource: "wikidata")
                ]
            };
            var registry = new MediaProviderRegistry([provider]);
            var pipeline = new MatchingPipeline(
                [],
                [],
                providerRegistry: registry,
                tieredResolver: new TieredMetadataResolver(
                    registry,
                    new ResolvedIdentityCache(metadataCache),
                    []));

            using (metadataCache.BeginBypassScope())
            {
                await pipeline.ProcessAsync(@"C:\media\Example.2024.mkv");
                await pipeline.ProcessAsync(@"C:\media\Example.2024.mkv");
            }
            calls.Should().HaveCount(2);

            await pipeline.ProcessAsync(@"C:\media\Example.2024.mkv");
            await pipeline.ProcessAsync(@"C:\media\Example.2024.mkv");

            calls.Should().HaveCount(3);
        }
        finally
        {
            Directory.Delete(cacheDirectory.FullName, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(KindFallbackOrders))]
    public async Task ResolveAsync_ProvidersMiss_FollowsKindTierOrder(
        MediaKinds kind,
        string[] expectedOrder)
    {
        var calls = new List<string>();
        var providers = expectedOrder
            .Select(id =>
                new RecordingProvider(
                    id,
                    kind,
                    ProviderAuthMode.ApiKey,
                    calls))
            .ToList();
        providers[^1].Results =
            [new MediaCandidate(
                "resolved",
                "Example",
                kind,
                ProviderSource: providers[^1].Id)];
        var cache = new RecordingCache();
        var resolver = CreateResolver(providers, cache);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", kind));

        result.IsSuccess.Should().BeTrue();
        calls.Should().Equal(expectedOrder);
        result.ProviderId.Should().Be(expectedOrder[^1]);
    }

    [Fact]
    public async Task ResolveAsync_TierOneBelowMatchEvidenceThreshold_FallsThroughToTierTwo()
    {
        var calls = new List<string>();
        var tmdb = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "wrong",
                    "Completely Different",
                    MediaKinds.Movie,
                    PremiereYear: 1999,
                    ProviderSource: "tmdb")
            ]
        };
        var wikidata = new RecordingProvider(
            "wikidata",
            MediaKinds.Movie,
            ProviderAuthMode.Keyless,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "resolved",
                    "Example",
                    MediaKinds.Movie,
                    PremiereYear: 2024,
                    ProviderSource: "wikidata")
            ]
        };
        var resolver = CreateResolver([tmdb, wikidata], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie, Year: 2024));

        result.IsSuccess.Should().BeTrue();
        result.ProviderId.Should().Be("wikidata");
        calls.Should().Equal("tmdb", "wikidata");
    }

    [Fact]
    public async Task ResolveAsync_AnimeTierOneBelowSeriesMatchEvidenceThreshold_FallsThroughToTierTwo()
    {
        var calls = new List<string>();
        var anidb = new RecordingProvider(
            "anidb",
            MediaKinds.Anime,
            ProviderAuthMode.Keyless,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "wrong",
                    "Completely Different",
                    MediaKinds.Anime,
                    PremiereYear: 1999,
                    ProviderSource: "anidb")
            ]
        };
        var jikan = new RecordingProvider(
            "jikan",
            MediaKinds.Anime,
            ProviderAuthMode.Keyless,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "resolved",
                    "Cowboy Bebop",
                    MediaKinds.Anime,
                    PremiereYear: 1998,
                    ProviderSource: "jikan")
            ]
        };
        var resolver = CreateResolver([anidb, jikan], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Cowboy Bebop", MediaKinds.Anime));

        result.IsSuccess.Should().BeTrue();
        result.ProviderId.Should().Be("jikan");
        calls.Should().Equal("anidb", "jikan");
    }

    [Fact]
    public async Task ResolveAsync_AniListMiss_AutomaticMode_FallsBackToJikan()
    {
        var calls = new List<string>();
        var anilist = new RecordingProvider(
            "anilist",
            MediaKinds.Anime,
            ProviderAuthMode.Keyless,
            calls);
        var jikan = new RecordingProvider(
            "jikan",
            MediaKinds.Anime,
            ProviderAuthMode.Keyless,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "1",
                    "Cowboy Bebop",
                    MediaKinds.Anime,
                    Ids: new ExternalIds(MalId: "1"),
                    ProviderSource: "jikan")
            ]
        };
        var resolver = CreateResolver([anilist, jikan], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Cowboy Bebop", MediaKinds.Anime));

        result.IsSuccess.Should().BeTrue();
        result.ProviderId.Should().Be("jikan");
        calls.Should().Equal("anilist", "jikan");
    }

    [Fact]
    public async Task ResolveAsync_AniListMiss_PinnedMode_DoesNotCallJikan()
    {
        var calls = new List<string>();
        var anilist = new RecordingProvider(
            "anilist",
            MediaKinds.Anime,
            ProviderAuthMode.Keyless,
            calls);
        var jikan = new RecordingProvider(
            "jikan",
            MediaKinds.Anime,
            ProviderAuthMode.Keyless,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "1",
                    "Cowboy Bebop",
                    MediaKinds.Anime,
                    ProviderSource: "jikan")
            ]
        };
        var resolver = CreateResolver([anilist, jikan], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Cowboy Bebop", MediaKinds.Anime),
            "anilist");

        result.Status.Should().Be(MetadataResolutionStatus.NoMatch);
        calls.Should().Equal("anilist");
    }

    [Fact]
    public async Task ResolveAsync_ValidSidecar_UsesTierZeroBeforeCacheOrProviders()
    {
        var local = new RecordingLocal(
            movies:
            [
                new Movie(
                    "Local Movie",
                    2024,
                    ExternalIds: ExternalIds.Create(ExternalIdType.Imdb, "1234567"))
            ]);
        var cache = new RecordingCache();
        var calls = new List<string>();
        var online = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls);
        var resolver = CreateResolver([online], cache, [local]);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Local Movie", MediaKinds.Movie),
            new MetadataResolutionOptions(FilePath: @"C:\media\movie.mkv"));

        result.Tier.Should().Be(MetadataResolutionTier.Sidecar);
        result.Candidates.Should().ContainSingle();
        result.Candidates[0].ProviderSource.Should().Be("local");
        result.Candidates[0].ExternalIds.ImdbId.Should().Be("tt1234567");
        cache.GetCount.Should().Be(0);
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_ValidEpisodeSidecar_CallsNoProvider()
    {
        var local = new RecordingLocal(
            episode: new Episode(
                "Example",
                1,
                2,
                "Second",
                ExternalIds: ExternalIds.Create(ExternalIdType.Tvdb, "81189")));
        var calls = new List<string>();
        var online = new RecordingProvider(
            "tvmaze",
            MediaKinds.TvEpisode,
            ProviderAuthMode.Keyless,
            calls);
        var resolver = CreateResolver([online], new RecordingCache(), [local]);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.TvEpisode, Season: 1, Episode: 2),
            new MetadataResolutionOptions(FilePath: @"C:\media\Example.S01E02.mkv"));

        result.Tier.Should().Be(MetadataResolutionTier.Sidecar);
        result.Candidates.Should().ContainSingle().Which.ExternalIds.TvdbId.Should().Be("81189");
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_MismatchedSidecarEpisode_DoesNotAcceptStaleIdentity()
    {
        var local = new RecordingLocal(
            episode: new Episode("Example", 1, 2, "Second"));
        var resolver = CreateResolver([], new RecordingCache(), [local]);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery(
                "Example",
                MediaKinds.TvEpisode,
                Season: 1,
                Episode: 1),
            new MetadataResolutionOptions(FilePath: @"C:\media\Show.S01E01.mkv"));

        result.Status.Should().Be(MetadataResolutionStatus.NoMatch);
    }

    [Fact]
    public async Task ResolveAsync_PinnedLocalProvider_UsesOnlyMatchingSidecar()
    {
        var local = new RecordingLocal(
            movies: [new Movie("Local Movie", 2024)]);
        var pinned = new RecordingProvider(
            "local",
            MediaKinds.Movie,
            ProviderAuthMode.LocalIndex,
            []);
        var resolver = CreateResolver([pinned], new RecordingCache(), [local]);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Local Movie", MediaKinds.Movie),
            new MetadataResolutionOptions(
                "local",
                @"C:\media\movie.mkv"));

        result.Status.Should().Be(MetadataResolutionStatus.Success);
        result.Tier.Should().Be(MetadataResolutionTier.Pinned);
        result.ProviderId.Should().Be("local");
    }

    [Fact]
    public async Task ResolveAsync_CacheHit_BypassesTierTwoAndThree()
    {
        var cached = new MediaCandidate(
            "cached",
            "Cached Movie",
            MediaKinds.Movie,
            ProviderSource: "wikidata");
        var cache = new RecordingCache
        {
            Value = [cached]
        };
        var calls = new List<string>();
        var provider = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls);
        var resolver = CreateResolver([provider], cache);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Cached Movie", MediaKinds.Movie));

        result.Tier.Should().Be(MetadataResolutionTier.Cache);
        result.Candidates.Should().ContainSingle().Which.Should().Be(cached);
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_UnconfiguredPin_ReturnsTypedFailureWithoutFallback()
    {
        var calls = new List<string>();
        var pinned = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls)
        {
            IsConfigured = false
        };
        var fallback = new RecordingProvider(
            "wikidata",
            MediaKinds.Movie,
            ProviderAuthMode.Keyless,
            calls);
        var resolver = CreateResolver([pinned, fallback], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie),
            "tmdb");

        result.Status.Should().Be(MetadataResolutionStatus.NotConfigured);
        result.Tier.Should().Be(MetadataResolutionTier.Pinned);
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_EnabledImdbLocal_PrecedesWikidata()
    {
        var calls = new List<string>();
        var local = new RecordingProvider(
            "imdb-local",
            MediaKinds.Movie,
            ProviderAuthMode.LocalIndex,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "tt9500001",
                    "Synthetic Local",
                    MediaKinds.Movie,
                    PremiereYear: 2024,
                    Ids: new ExternalIds(ImdbId: "tt9500001"),
                    ProviderSource: "imdb-local")
            ]
        };
        var wikidata = new RecordingProvider(
            "wikidata",
            MediaKinds.Movie,
            ProviderAuthMode.Keyless,
            calls);
        var resolver = CreateResolver([local, wikidata], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Synthetic Local", MediaKinds.Movie, 2024));

        result.IsSuccess.Should().BeTrue();
        result.ProviderId.Should().Be("imdb-local");
        calls.Should().Equal("imdb-local");
    }

    [Fact]
    public async Task ResolveAsync_PinnedImdbLocal_UsesIndexWithoutSidecarPath()
    {
        var calls = new List<string>();
        var local = new RecordingProvider(
            "imdb-local",
            MediaKinds.Movie,
            ProviderAuthMode.LocalIndex,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "tt9500002",
                    "Synthetic Pinned",
                    MediaKinds.Movie,
                    PremiereYear: 2024,
                    Ids: new ExternalIds(ImdbId: "tt9500002"),
                    ProviderSource: "imdb-local")
            ]
        };
        var resolver = CreateResolver([local], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Synthetic Pinned", MediaKinds.Movie),
            "imdb-local");

        result.IsSuccess.Should().BeTrue();
        calls.Should().Equal("imdb-local");
    }

    [Fact]
    public async Task ResolveAsync_PinnedNoMatch_DoesNotCallFallbackProvider()
    {
        var calls = new List<string>();
        var pinned = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls);
        var fallback = new RecordingProvider(
            "wikidata",
            MediaKinds.Movie,
            ProviderAuthMode.Keyless,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "fallback",
                    "Example",
                    MediaKinds.Movie,
                    ProviderSource: "wikidata")
            ]
        };
        var resolver = CreateResolver([pinned, fallback], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie),
            "tmdb");

        result.Status.Should().Be(MetadataResolutionStatus.NoMatch);
        calls.Should().Equal("tmdb");
    }

    [Theory]
    [InlineData(MetadataResolutionStatus.NotConfigured, ProviderFailureKind.NotConfigured)]
    [InlineData(MetadataResolutionStatus.ProviderUnavailable, ProviderFailureKind.Unavailable)]
    public async Task ResolveAsync_PinnedErrorStatus_RecordsDiagnostic(
        MetadataResolutionStatus status,
        ProviderFailureKind expectedKind)
    {
        var diagnostics = new Mock<IProviderFailureDiagnostics>();
        RecordingProvider? pinned = status == MetadataResolutionStatus.NotConfigured
            ? new RecordingProvider(
                "tmdb",
                MediaKinds.Movie,
                ProviderAuthMode.ApiKey,
                [])
            {
                IsConfigured = false
            }
            : null;
        var registry = status == MetadataResolutionStatus.NotConfigured
            ? new MediaProviderRegistry([pinned!])
            : new MediaProviderRegistry([]);
        var resolver = new TieredMetadataResolver(
            registry,
            new RecordingCache(),
            [],
            failureDiagnostics: diagnostics.Object);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie),
            "tmdb");

        result.Status.Should().Be(status);
        diagnostics.Verify(
            candidate => candidate.Record(It.Is<ProviderFailure>(
                failure =>
                    failure.ProviderName == "tmdb" &&
                    failure.Kind == expectedKind)),
            Times.Once);
    }

    [Theory]
    [InlineData(MetadataResolutionStatus.Success)]
    [InlineData(MetadataResolutionStatus.NoMatch)]
    public async Task ResolveAsync_PinnedNeutralStatus_DoesNotRecordDiagnostic(
        MetadataResolutionStatus status)
    {
        var diagnostics = new Mock<IProviderFailureDiagnostics>();
        var calls = new List<string>();
        var pinned = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls);
        if (status == MetadataResolutionStatus.Success)
        {
            pinned.Results =
            [
                new MediaCandidate(
                    "tmdb-result",
                    "Example",
                    MediaKinds.Movie,
                    ProviderSource: "tmdb")
            ];
        }
        var resolver = new TieredMetadataResolver(
            new MediaProviderRegistry([pinned]),
            new RecordingCache(),
            [],
            failureDiagnostics: diagnostics.Object);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie),
            "tmdb");

        result.Status.Should().Be(status);
        diagnostics.Verify(
            candidate => candidate.Record(It.IsAny<ProviderFailure>()),
            Times.Never);
    }

    [Fact]
    public async Task MatchingPipeline_ProviderOnlySelection_PassesPinToTieredResolver()
    {
        var calls = new List<string>();
        var providers = new[]
        {
            new RecordingProvider(
                "tmdb",
                MediaKinds.Movie,
                ProviderAuthMode.ApiKey,
                calls),
            new RecordingProvider(
                "wikidata",
                MediaKinds.Movie,
                ProviderAuthMode.Keyless,
                calls)
            {
                Results =
                [
                    new MediaCandidate(
                        "fallback",
                        "Example",
                        MediaKinds.Movie,
                        PremiereYear: 2024,
                        ProviderSource: "wikidata")
                ]
            }
        };
        var registry = new MediaProviderRegistry(providers);
        var resolver = new TieredMetadataResolver(
            registry,
            new RecordingCache(),
            []);
        var pipeline = new MatchingPipeline(
            [],
            [],
            providerRegistry: registry,
            tieredResolver: resolver);

        var result = await pipeline.ProcessAsync(
            @"C:\media\Example.2024.mkv",
            MatchSelection.ForProvider("tmdb", MediaType.Movie));

        result.IsMatch.Should().BeFalse();
        calls.Should().Equal("tmdb");
    }

    [Fact]
    public async Task GetEpisodesAsync_CandidateWithStatus_UsesCandidateOverload()
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(item => item.Id).Returns("fixture");
        provider.SetupGet(item => item.DisplayName).Returns("Fixture");
        provider.SetupGet(item => item.IsConfigured).Returns(true);
        var candidate = new MediaCandidate(
            "42",
            "Example",
            MediaKinds.TvEpisode,
            ProviderSeriesId: "42",
            Status: "Ended",
            ProviderSource: "fixture");
        var expected = new Episode("Example", 1, 1, "Pilot");
        provider.Setup(item => item.GetEpisodesAsync(
                candidate,
                SortOrder.Airdate,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([expected]);
        provider.Setup(item => item.GetEpisodesAsync(
                It.IsAny<string>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "The string overload loses candidate metadata."));
        var resolver = new TieredMetadataResolver(
            new MediaProviderRegistry([provider.Object]),
            new RecordingCache(),
            []);

        var episodes = await resolver.GetEpisodesAsync(
            candidate,
            SortOrder.Airdate);

        episodes.Should().ContainSingle().Which.Should().Be(expected);
        provider.Verify(item => item.GetEpisodesAsync(
                candidate,
                SortOrder.Airdate,
                It.IsAny<CancellationToken>()),
            Times.Once);
        provider.Verify(item => item.GetEpisodesAsync(
                It.IsAny<string>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static TieredMetadataResolver CreateResolver(
        IReadOnlyList<RecordingProvider> providers,
        RecordingCache cache,
        IReadOnlyList<RecordingLocal>? localProviders = null) =>
        new(
            new MediaProviderRegistry(providers),
            cache,
            localProviders ?? []);

    private static HttpResponseMessage CreateJsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class RecordingCache : IResolvedIdentityCache
    {
        public IReadOnlyList<MediaCandidate>? Value { get; set; }

        public int GetCount { get; private set; }

        public int SetCount { get; private set; }

        public Task<IReadOnlyList<MediaCandidate>?> GetAsync(
            ResolvedIdentityCacheKey key,
            CancellationToken ct = default)
        {
            GetCount++;
            return Task.FromResult(Value);
        }

        public Task SetAsync(
            ResolvedIdentityCacheKey key,
            IReadOnlyList<MediaCandidate> candidates,
            CancellationToken ct = default)
        {
            SetCount++;
            Value = candidates;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLocal(
        IReadOnlyList<Movie>? movies = null,
        Episode? episode = null) :
        ILocalMetadataProvider, IMovieProvider
    {
        public string Name => "Local";

        public Task<IReadOnlyList<Movie>> SearchAsync(
            string query,
            int? year = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Movie>>([]);

        public Task<MovieInfo> GetMovieInfoAsync(
            Movie movie,
            CancellationToken ct = default) =>
            Task.FromResult(new MovieInfo(
                movie.Name,
                movie.Year,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));

        public Task<IReadOnlyList<Movie>> SearchByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult(movies ?? []);

        public Task<Episode?> SearchEpisodeByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult(episode);

        public Task<MovieInfo?> GetMovieInfoByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult<MovieInfo?>(movies is { Count: > 0 }
                ? new MovieInfo(
                    movies[0].Name,
                    movies[0].Year,
                    movies[0].TmdbId,
                    movies[0].ImdbId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    [],
                    [],
                    ExternalIds: movies[0].ExternalIds)
                : null);

        public Task<SeriesInfo?> GetSeriesInfoByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult<SeriesInfo?>(episode is null
                ? null
                : new SeriesInfo(
                    episode.SeriesName,
                    episode.SeriesId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    ExternalIds: episode.ExternalIds));
    }

    private sealed class RecordingProvider(
        string id,
        MediaKinds kinds,
        ProviderAuthMode authMode,
        IList<string> calls) :
        IMediaMetadataProvider
    {
        public IReadOnlyList<MediaCandidate> Results { get; set; } = [];

        public IReadOnlyList<Episode> Episodes { get; set; } = [];

        public string Id { get; } = id;

        public string DisplayName => Id;

        public MediaKinds SupportedKinds { get; } = kinds;

        public ProviderAuthMode AuthMode { get; } = authMode;

        public bool IsConfigured { get; set; } = true;

        public string? AttributionText => null;

        public string? AttributionUrl => null;

        public Task<IReadOnlyList<MediaCandidate>> SearchAsync(
            MediaSearchQuery query,
            CancellationToken ct = default)
        {
            calls.Add(Id);
            return Task.FromResult(Results);
        }

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            string providerSeriesId,
            SortOrder order = SortOrder.Airdate,
            CancellationToken ct = default) =>
            Task.FromResult(Episodes);

        public Task<MediaCandidate?> LookupByExternalIdAsync(
            ExternalIdType idType,
            string externalId,
            CancellationToken ct = default)
        {
            calls.Add($"{Id}:lookup");
            return Task.FromResult<MediaCandidate?>(null);
        }
    }

    private sealed class FixedMovieProvider(
        Movie movie,
        ExternalIds? detailIds = null,
        string providerId = "wikidata") :
        IMovieProvider, IProviderIdentity
    {
        public string Name => "Fixture";

        public string ProviderId { get; } = providerId;

        public int DetailRequests { get; private set; }

        public Task<IReadOnlyList<Movie>> SearchAsync(
            string query,
            int? year = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Movie>>([movie]);

        public Task<MovieInfo> GetMovieInfoAsync(
            Movie requested,
            CancellationToken ct = default)
        {
            DetailRequests++;
            return Task.FromResult(new MovieInfo(
                movie.Name,
                movie.Year,
                detailIds is not null
                    ? int.Parse(detailIds.TmdbId!)
                    : movie.TmdbId,
                movie.ImdbId,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                [],
                ProviderId: movie.ProviderId,
                ExternalIds: detailIds ?? movie.ExternalIds));
        }
    }

    private sealed class FixedEpisodeProvider(
        string seriesName,
        string providerId = "tvmaze") :
        IEpisodeProvider, IProviderIdentity
    {
        public string Name => "Fixture";

        public string ProviderId { get; } = providerId;

        public int DetailRequests { get; private set; }

        public Task<IReadOnlyList<SearchResult>> SearchAsync(
            string query,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SearchResult>>(
                [new SearchResult(seriesName, 42)]);

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            SearchResult series,
            SortOrder order = SortOrder.Airdate,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Episode>>(
                [new Episode(seriesName, 1, 2, "Second")]);

        public Task<SeriesInfo> GetSeriesInfoAsync(
            SearchResult series,
            CancellationToken ct = default)
        {
            DetailRequests++;
            return Task.FromResult(new SeriesInfo(
                seriesName,
                "42",
                null,
                null,
                null,
                null,
                null,
                []));
        }
    }
}
