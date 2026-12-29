using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Sqlite;
using MediaMatch.Infrastructure.Tests.Caching;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class TvMazeEpisodeProviderTests
{
    private static readonly ApiConfiguration _config = new()
    {
        TvMazeBaseUrl = "https://api.tvmaze.com",
        CacheTtlMinutes = 60
    };

    [Fact]
    public void Capabilities_DeclareLocalizedEpisodeTitlesUnsupported()
    {
        var provider = CreateProvider(SingleResponseHandler(HttpStatusCode.OK, "[]"));

        ((IEpisodeProviderCapabilities)provider)
            .SupportsLocalizedEpisodeTitles.Should().BeFalse();
    }

    [Fact]
    public async Task SearchAsync_ValidAndMalformedResults_PreservesAmbiguousCandidates()
    {
        const string json = """
            [
              {"score":1,"show":{"id":169,"name":"Breaking Bad"}},
              {"score":0.8,"show":{"id":170,"name":"Breaking Bad"}},
              {"score":0.7,"show":{"id":0,"name":"Invalid"}},
              {"score":0.6,"show":{"id":171,"name":""}},
              {"score":0.5,"show":null}
            ]
            """;
        var provider = CreateProvider(SingleResponseHandler(HttpStatusCode.OK, json));

        var results = await provider.SearchAsync("Breaking Bad");

        results.Should().HaveCount(2);
        results.Select(result => result.Id).Should().Equal(169, 170);
        results.Select(result => result.Name).Should().OnlyContain(name => name == "Breaking Bad");
    }

    [Fact]
    public async Task SearchAsync_EmptyResponse_ReturnsEmpty()
    {
        var provider = CreateProvider(SingleResponseHandler(
            HttpStatusCode.OK,
            "[]"));

        var results = await provider.SearchAsync("Missing Show");

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task UnifiedAdapterSearchAsync_ManyResults_IssuesOnlySearchRequest()
    {
        var json = "[" +
            string.Join(
                ",",
                Enumerable.Range(1, 20)
                    .Select(id =>
                        $$$"""{"score":1,"show":{"id":{{{id}}},"name":"Series {{{id}}}"}}""")) +
            "]";
        var handler = RecordingHandler(HttpStatusCode.OK, json);
        var legacy = CreateProvider(handler.Object);
        var adapter = new LegacyMediaMetadataProviderAdapter(
            "tvmaze",
            "TVmaze",
            null,
            legacy,
            MediaMatch.Core.Providers.ProviderAuthMode.Keyless,
            episodeNativeIdType: MediaMatch.Core.Providers.ExternalIdType.TvMaze);

        var results = await adapter.SearchAsync(
            new MediaSearchQuery("Series", MediaKinds.TvEpisode));

        results.Should().HaveCount(20);
        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(request =>
                request.RequestUri!.PathAndQuery.StartsWith(
                    "/search/shows",
                    StringComparison.Ordinal)),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task UnifiedAdapterEndedSeries_EpisodeLookup_PersistsThirtyDayTtl()
    {
        const string searchJson =
            """[{"score":1,"show":{"id":169,"name":"Breaking Bad","status":"Ended"}}]""";
        const string episodesJson =
            """[{"id":1,"season":1,"number":1,"name":"Pilot","airdate":"2008-01-20"}]""";
        var handler = RecordingTvMazeHandler(searchJson, episodesJson);
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_tvmaze_adapter_ttl_");
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        try
        {
            var time = new FakeTimeProvider(now);
            using var memory = new MemoryCache(new MemoryCacheOptions());
            using var store = new SqliteMetadataCacheStore(directory.FullName, time);
            var cache = new MetadataCache(
                memory,
                timeProvider: time,
                store: store);
            var provider = CreateProvider(handler.Object, cache: cache);
            var adapter = CreateAdapter(provider);

            var candidates = await adapter.SearchAsync(
                new MediaSearchQuery("Breaking Bad", MediaKinds.TvEpisode));
            candidates.Should().ContainSingle()
                .Which.Status.Should().Be("Ended");

            await CreateAdapter(provider).GetEpisodesAsync(
                candidates[0]);

            await using var connection = new SqliteConnection(
                $"Data Source={Path.Combine(directory.FullName, "metadata.db")}");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT expires_utc
                FROM provider_cache
                WHERE operation = 'episodes';
                """;
            var expires = DateTimeOffset.FromUnixTimeSeconds(
                Convert.ToInt64(await command.ExecuteScalarAsync()));

            expires.Should().BeCloseTo(now.AddDays(30), TimeSpan.FromSeconds(1));
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task GetEpisodesAsync_LegacyThenUnified_ReusesOneEpisodeCacheEntry()
    {
        const string searchJson =
            """[{"score":1,"show":{"id":169,"name":"Breaking Bad","status":"Ended"}}]""";
        const string episodesJson =
            """[{"id":1,"season":1,"number":1,"name":"Pilot","airdate":"2008-01-20"}]""";
        var episodeRequests = 0;
        var handler = RecordingTvMazeHandler(
            searchJson,
            episodesJson,
            () => Interlocked.Increment(ref episodeRequests));
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_tvmaze_cache_key_");
        try
        {
            using var memory = new MemoryCache(new MemoryCacheOptions());
            using var store = new SqliteMetadataCacheStore(directory.FullName);
            var cache = new MetadataCache(memory, store: store);
            var provider = CreateProvider(handler.Object, cache: cache);
            var adapter = CreateAdapter(provider);

            var legacy = await provider.GetEpisodesAsync(
                new SearchResult("Legacy display title", 169, Status: "Ended"));
            var candidates = await adapter.SearchAsync(
                new MediaSearchQuery("Breaking Bad", MediaKinds.TvEpisode));
            var unified = await CreateAdapter(provider).GetEpisodesAsync(candidates[0]);

            legacy[0].SeriesName.Should().Be("Legacy display title");
            unified[0].SeriesName.Should().Be("Breaking Bad");
            episodeRequests.Should().Be(1);
            await using var connection = new SqliteConnection(
                $"Data Source={Path.Combine(directory.FullName, "metadata.db")}");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT COUNT(*)
                FROM provider_cache
                WHERE operation = 'episodes';
                """;
            Convert.ToInt32(await command.ExecuteScalarAsync()).Should().Be(1);
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task GetEpisodesAsync_IdentityCompleteRows_ReturnsAirdateMetadata()
    {
        const string json = """
            [
              {"id":12193,"season":1,"number":2,"name":"Cat's in the Bag...","airdate":"2008-01-27"},
              {"id":12192,"season":1,"number":1,"name":"Pilot","airdate":"2008-01-20"},
              {"id":12194,"season":null,"number":3,"name":"Missing season","airdate":"2008-02-03"},
              {"id":12195,"season":2,"number":null,"name":"Missing number","airdate":"2009-03-08"}
            ]
            """;
        var handler = RecordingHandler(HttpStatusCode.OK, json);
        var provider = CreateProvider(handler.Object);

        var episodes = await provider.GetEpisodesAsync(
            new SearchResult("Breaking Bad", 169));

        episodes.Should().HaveCount(3);
        episodes[0].Should().Be(new Episode(
            "Breaking Bad",
            1,
            1,
            "Pilot",
            AirDate: new SimpleDate(2008, 1, 20),
            SeriesId: "169",
            SortOrder: SortOrder.Airdate));
        episodes[1].EpisodeNumber.Should().Be(2);
        episodes[2].Season.Should().Be(0);
        episodes[2].EpisodeNumber.Should().Be(1);
        episodes[2].Special.Should().Be(1);
        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(request =>
                request.RequestUri!.PathAndQuery == "/shows/169/episodes?specials=1"),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetEpisodesAsync_NumberedAndUnnumberedSpecials_AssignsUniqueSeasonZeroNumbers()
    {
        const string json = """
            [
              {"id":1,"season":0,"number":3,"name":"Numbered special","airdate":"2020-01-01"},
              {"id":2,"season":0,"number":null,"name":"Unnumbered special","airdate":"2020-01-02"},
              {"id":3,"season":0,"number":null,"name":"Another special","airdate":"2020-01-03"}
            ]
            """;
        var provider = CreateProvider(SingleResponseHandler(HttpStatusCode.OK, json));

        var episodes = await provider.GetEpisodesAsync(
            new SearchResult("Specials", 42));

        episodes.Select(episode => episode.Season).Should().OnlyContain(season => season == 0);
        episodes.Select(episode => episode.EpisodeNumber).Should().Equal(3, 4, 5);
        episodes.Select(episode => episode.Special).Should().Equal(3, 4, 5);
    }

    [Theory]
    [InlineData(SortOrder.DvdOrder)]
    [InlineData(SortOrder.AbsoluteNumber)]
    public async Task GetEpisodesAsync_UnsupportedOrder_RejectsWithoutRequest(
        SortOrder sortOrder)
    {
        var handler = RecordingHandler(
            HttpStatusCode.OK,
            """[{"season":1,"number":1,"name":"Pilot","airdate":"2008-01-20"}]""");
        var provider = CreateProvider(handler.Object);

        var episodes = await provider.GetEpisodesAsync(
            new SearchResult("Breaking Bad", 169),
            sortOrder);

        episodes.Should().BeEmpty();
        handler.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetSeriesInfoAsync_MismatchedShowId_RejectsResult()
    {
        const string json = """{"id":170,"name":"Another Show"}""";
        var provider = CreateProvider(SingleResponseHandler(HttpStatusCode.OK, json));

        var act = () => provider.GetSeriesInfoAsync(
            new SearchResult("Breaking Bad", 169));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*170*169*");
    }

    [Fact]
    public async Task GetSeriesInfoAsync_ValidShow_MapsIdentityAndAttributionFields()
    {
        const string json = """
            {
              "id":169,
              "name":"Breaking Bad",
              "summary":"A chemistry teacher starts making methamphetamine.",
              "network":{"name":"AMC"},
              "status":"Ended",
              "runtime":60,
              "averageRuntime":47,
              "genres":["Drama","Crime"],
              "rating":{"average":9.2},
              "image":{"medium":"https://static.tvmaze.com/bb-medium.jpg","original":"https://static.tvmaze.com/bb-original.jpg"},
              "premiered":"2008-01-20",
              "language":"English",
              "externals":{"imdb":"tt0903747","thetvdb":81189}
            }
            """;
        var provider = CreateProvider(SingleResponseHandler(HttpStatusCode.OK, json));

        var info = await provider.GetSeriesInfoAsync(
            new SearchResult("Breaking Bad", 169));

        info.Id.Should().Be("169");
        info.Name.Should().Be("Breaking Bad");
        info.ImdbId.Should().Be("tt0903747");
        info.Network.Should().Be("AMC");
        info.Runtime.Should().Be(47);
        info.StartDate.Should().Be(new SimpleDate(2008, 1, 20));
        info.PosterUrl.Should().EndWith("bb-original.jpg");
        info.ExternalIds.Should().Be(new ExternalIds(
            ImdbId: "tt0903747",
            TvdbId: "81189",
            TvMazeId: "169"));
    }

    [Theory]
    [InlineData("<p><b>The Office</b>, a documentary &amp; a comedy.</p><p>In Scranton.</p>",
        "The Office, a documentary & a comedy. In Scranton.")]
    [InlineData("Plain text with 2 < 3.", "Plain text with 2 < 3.")]
    [InlineData("<p></p>", "")]
    [InlineData(null, null)]
    public async Task GetSeriesInfoAsync_HtmlSummary_ReturnsPlainOverview(string? summary, string? expected)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { id = 526, name = "The Office", summary });
        var provider = CreateProvider(SingleResponseHandler(HttpStatusCode.OK, json));

        var info = await provider.GetSeriesInfoAsync(new SearchResult("The Office", 526));

        info.Overview.Should().Be(expected);
    }

    [Fact]
    public async Task SearchAsync_TransientRateLimit_RetriesAndCachesResult()
    {
        var callCount = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                callCount++;
                var response = new HttpResponseMessage(
                    callCount == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """[{"score":1,"show":{"id":169,"name":"Breaking Bad"}}]""",
                        Encoding.UTF8,
                        "application/json")
                };
                if (callCount == 1)
                    response.Headers.RetryAfter =
                        new System.Net.Http.Headers.RetryConditionHeaderValue(
                            TimeSpan.Zero);
                return response;
            });
        var provider = CreateProvider(handler.Object, maxRetries: 1);

        var first = await provider.SearchAsync("Breaking Bad");
        var second = await provider.SearchAsync("Breaking Bad");

        first.Should().ContainSingle();
        second.Should().BeEquivalentTo(first);
        callCount.Should().Be(2);
    }

    [Fact]
    public void IsConfigured_WithoutCredentials_IsTrue()
    {
        var provider = CreateProvider(
            RecordingHandler(HttpStatusCode.OK, "[]").Object);

        provider.IsConfigured.Should().BeTrue();
    }

    private static TvMazeEpisodeProvider CreateProvider(
        HttpMessageHandler handler,
        int maxRetries = 0,
        MetadataCache? cache = null)
    {
        var http = new MediaMatchHttpClient(
            new HttpClient(handler),
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries);
        return new TvMazeEpisodeProvider(
            http,
            cache ?? MetadataCacheTestFactory.Create(),
            _config,
            NullLogger<TvMazeEpisodeProvider>.Instance);
    }

    private static LegacyMediaMetadataProviderAdapter CreateAdapter(
        TvMazeEpisodeProvider provider) =>
        new(
            "tvmaze",
            "TVMaze",
            null,
            provider,
            ProviderAuthMode.Keyless,
            episodeNativeIdType: ExternalIdType.TvMaze);

    private static Mock<HttpMessageHandler> RecordingTvMazeHandler(
        string searchJson,
        string episodesJson,
        Action? onEpisodeRequest = null)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((
                HttpRequestMessage request,
                CancellationToken _) =>
            {
                var isSearch = request.RequestUri!.AbsolutePath == "/search/shows";
                if (!isSearch)
                    onEpisodeRequest?.Invoke();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        isSearch ? searchJson : episodesJson,
                        Encoding.UTF8,
                        "application/json")
                };
            });
        return handler;
    }

    private static HttpMessageHandler SingleResponseHandler(
        HttpStatusCode statusCode,
        string content) =>
        RecordingHandler(statusCode, content).Object;

    private static Mock<HttpMessageHandler> RecordingHandler(
        HttpStatusCode statusCode,
        string content)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(
                    content,
                    Encoding.UTF8,
                    "application/json")
            });
        return handler;
    }
}
