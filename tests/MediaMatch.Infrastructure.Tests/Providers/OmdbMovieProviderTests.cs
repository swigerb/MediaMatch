using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Tests.Caching;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class OmdbMovieProviderTests
{
    [Fact]
    public async Task SearchAsync_MapsImdbIdentity()
    {
        const string json = """
            {"Search":[{"Title":"The Matrix","Year":"1999","imdbID":"tt0133093"}],"totalResults":"1","Response":"True"}
            """;
        var provider = CreateProvider(json);

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().ContainSingle().Which.Should().Be(
            new Movie("The Matrix", 1999, ImdbId: "tt0133093"));
    }

    [Fact]
    public async Task GetMovieInfoAsync_MapsDetailAndCast()
    {
        const string json = """
            {"Title":"The Matrix","Year":"1999","imdbID":"tt0133093","Rated":"R","Runtime":"136 min","Genre":"Action, Sci-Fi","Director":"Lana Wachowski","Actors":"Keanu Reeves, Laurence Fishburne","Plot":"A hacker follows a rabbit.","Language":"English","Poster":"https://example/poster.jpg","imdbRating":"8.7","Response":"True"}
            """;
        var provider = CreateProvider(json);

        var result = await provider.GetMovieInfoAsync(
            new Movie("The Matrix", 1999, ImdbId: "tt0133093"));

        result.ImdbId.Should().Be("tt0133093");
        result.Rating.Should().Be(8.7);
        result.Runtime.Should().Be(136);
        result.Cast.Select(person => person.Name)
            .Should().Equal("Keanu Reeves", "Laurence Fishburne");
        result.Crew.Should().ContainSingle()
            .Which.Job.Should().Be("Director");
    }

    [Fact]
    public async Task SearchAsync_TitleAndYear_UsesExpectedOmdbQuery()
    {
        string? requestedUrl = null;
        var provider = CreateProvider(
            request =>
            {
                requestedUrl = request.RequestUri!.ToString();
                return JsonResponse(
                    """{"Search":[{"Title":"The Matrix","Year":"1999","imdbID":"tt0133093"}],"Response":"True"}""");
            });

        await provider.SearchAsync("The Matrix", 1999);

        requestedUrl.Should().Contain("type=movie")
            .And.Contain("s=The Matrix")
            .And.Contain("y=1999");
    }

    [Fact]
    public async Task GetMovieInfoAsync_ImdbId_UsesExactOmdbLookup()
    {
        string? requestedUrl = null;
        var provider = CreateProvider(
            request =>
            {
                requestedUrl = request.RequestUri!.ToString();
                return JsonResponse(
                    """{"Title":"The Matrix","Year":"1999","imdbID":"tt0133093","Response":"True"}""");
            });

        await provider.GetMovieInfoAsync(
            new Movie("The Matrix", 1999, ImdbId: "tt0133093"));

        requestedUrl.Should().Contain("i=tt0133093")
            .And.NotContain("s=");
    }

    [Fact]
    public async Task SearchAsync_SeriesResults_PreservesBasicMetadataWithoutDetailRequests()
    {
        const string json = """
            {"response":"True","search":[
              {"title":"Dexter","year":"2006–2013","type":"series","imdbID":"tt0773262",
               "poster":"https://example.org/dexter.jpg"},
              {"title":"Dexter: Origins","year":"N/A","type":"series","imdbID":"tt1234567","poster":"N/A"}
            ]}
            """;
        var requests = 0;
        IEpisodeProvider provider = CreateUnifiedProvider(_ =>
        {
            requests++;
            return JsonResponse(json);
        });

        var results = await provider.SearchAsync("Dexter");

        results.Should().HaveCount(2);
        var match = results.Single(result => result.ProviderId == "tt0773262");
        match.Name.Should().Be("Dexter");
        match.Details.Should().BeNull("a search summary is not a complete series record");
        match.YearRange.Should().Be("2006–2013");
        match.MediaType.Should().Be("series");
        match.PosterUrl.Should().Be("https://example.org/dexter.jpg");
        var sparse = results.Single(result => result.ProviderId == "tt1234567");
        sparse.YearRange.Should().BeNull();
        sparse.PosterUrl.Should().BeNull();
        requests.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetSeriesInfoAsync_WithEpisodeLookup_ReusesRichSeriesDetails(bool detailsFirst)
    {
        const string detail = """
            {
              "response":"True","title":"North Shore","imdbID":"tt1234567","type":"series",
              "year":"2020–2021","totalSeasons":"2","runtime":"48 min","genre":"Drama, Mystery",
              "imdbRating":"8.4","imdbVotes":"1,234,567","language":"English","country":"Canada",
              "production":"Coastal Studios","plot":"Two detectives search the coast.",
              "poster":"https://example.org/shore.jpg"
            }
            """;
        const string firstSeason = """
            {"response":"True","title":"North Shore","season":"1","episodes":[
              {"episode":"1","title":"Pilot","released":"2020-01-01","imdbID":"tt1234568","imdbRating":"7.9"}
            ]}
            """;
        const string secondSeason = """
            {"response":"True","title":"North Shore","season":"2","episodes":[
              {"episode":"1","title":"Return","released":"2021-01-01","imdbID":"tt1234569","imdbRating":"N/A"}
            ]}
            """;
        var requests = 0;
        IEpisodeProvider provider = CreateUnifiedProvider(request =>
        {
            requests++;
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            return query["season"] switch
            {
                null => JsonResponse(detail),
                "1" => JsonResponse(firstSeason),
                "2" => JsonResponse(secondSeason),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
        var series = new SearchResult("North Shore", 0, ProviderId: "tt1234567");

        var info = detailsFirst ? await provider.GetSeriesInfoAsync(series) : null;
        var episodes = await provider.GetEpisodesAsync(series);
        info ??= await provider.GetSeriesInfoAsync(series);

        info.Id.Should().Be("tt1234567");
        info.ImdbId.Should().Be("tt1234567");
        info.Name.Should().Be("North Shore");
        info.MediaType.Should().Be("series");
        info.YearRange.Should().Be("2020–2021");
        info.SeasonCount.Should().Be(2);
        info.Runtime.Should().Be(48);
        info.Genres.Should().Equal("Drama", "Mystery");
        info.Rating.Should().Be(8.4);
        info.Votes.Should().Be(1_234_567);
        info.Language.Should().Be("English");
        info.Country.Should().Be("Canada");
        info.Network.Should().Be("Coastal Studios");
        info.Overview.Should().Be("Two detectives search the coast.");
        info.PosterUrl.Should().Be("https://example.org/shore.jpg");
        episodes.Select(episode => episode.Season).Should().Equal(1, 2);
        episodes[0].SeriesId.Should().Be("tt1234567");
        episodes[0].ProviderId.Should().Be("tt1234568");
        episodes[0].Rating.Should().Be(7.9);
        episodes[1].ProviderId.Should().Be("tt1234569");
        episodes[1].Rating.Should().BeNull();
        requests.Should().Be(3, "the series detail and each season should be fetched only once");
    }

    [Fact]
    public async Task GetSeriesInfoAsync_UnavailableSeriesFields_OmitsPlaceholders()
    {
        const string json = """
            {
              "response":"True","title":"Untitled","imdbID":"tt1234567","year":"N/A","type":"N/A",
              "runtime":"N/A","genre":"N/A","language":"N/A","country":"N/A","production":"N/A",
              "plot":"N/A","poster":"N/A","imdbRating":"N/A","imdbVotes":"N/A","totalSeasons":"N/A"
            }
            """;
        IEpisodeProvider provider = CreateUnifiedProvider(_ => JsonResponse(json));
        var series = new SearchResult("Search label", 0, ProviderId: "tt1234567");

        var info = await provider.GetSeriesInfoAsync(series);

        info.Id.Should().Be("tt1234567");
        info.Name.Should().Be("Untitled");
        info.YearRange.Should().BeNull();
        info.MediaType.Should().BeNull();
        info.SeasonCount.Should().BeNull();
        info.Runtime.Should().BeNull();
        info.Genres.Should().BeEmpty();
        info.Rating.Should().BeNull();
        info.Votes.Should().BeNull();
        info.Language.Should().BeNull();
        info.Country.Should().BeNull();
        info.Network.Should().BeNull();
        info.Overview.Should().BeNull();
        info.PosterUrl.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "null")]
    [InlineData(HttpStatusCode.OK, "invalid JSON")]
    public async Task SearchAsync_FailedSeriesResponse_LogsAndAllowsSameQueryToRecover(
        HttpStatusCode status, string body)
    {
        var logger = new Mock<ILogger<OmdbMovieProvider>>();
        logger.Setup(log => log.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var requests = 0;
        IEpisodeProvider provider = CreateUnifiedProvider(
            _ => ++requests == 1
                ? new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
                : JsonResponse("""{"response":"True","search":[{"title":"Dexter","imdbID":"tt0773262"}]}"""),
            logger.Object);

        (await provider.SearchAsync("Dexter")).Should().BeEmpty();
        logger.Invocations.Should().Contain(call =>
            call.Method.Name == nameof(ILogger.Log) && (LogLevel)call.Arguments[0]! >= LogLevel.Warning);

        var retry = await provider.SearchAsync("Dexter");

        retry.Should().ContainSingle().Which.ProviderId.Should().Be("tt0773262");
        requests.Should().Be(2);
    }

    [Fact]
    public async Task SearchAsync_SeriesCanceledDuringRequest_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        IEpisodeProvider provider = CreateUnifiedProvider(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        var search = () => provider.SearchAsync("Dexter", cancellation.Token);

        await search.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetSeasonEpisodesAsync_ValidSeason_MapsEpisodeIdentity()
    {
        var provider = CreateProvider(
            """{"Title":"Breaking Bad","Season":"1","Episodes":[{"Title":"Pilot","Released":"2008-01-20","Episode":"1","imdbID":"tt0959621"}],"Response":"True"}""");

        var episodes = await provider.GetSeasonEpisodesAsync(
            "tt0903747",
            "Breaking Bad",
            1);

        episodes.Should().ContainSingle();
        episodes[0].SeriesName.Should().Be("Breaking Bad");
        episodes[0].Season.Should().Be(1);
        episodes[0].EpisodeNumber.Should().Be(1);
        episodes[0].ExternalIds!.ImdbId.Should().Be("tt0959621");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1234567")]
    [InlineData("tt123")]
    [InlineData("tt123ABC7")]
    public async Task SeriesEpisodePaths_MalformedImdbId_IssueNoRequests(
        string seriesImdbId)
    {
        var requestCount = 0;
        var provider = CreateUnifiedProvider(
            handler =>
            {
                requestCount++;
                return JsonResponse("""{"Response":"False","Error":"not found"}""");
            });

        var unified = await ((IMediaMetadataProvider)provider)
            .GetEpisodesAsync(seriesImdbId, SortOrder.Airdate);
        var season = await provider.GetSeasonEpisodesAsync(
            seriesImdbId,
            "Breaking Bad",
            1);
        var info = await provider.GetSeriesInfoAsync(seriesImdbId);

        unified.Should().BeEmpty();
        season.Should().BeEmpty();
        info.Should().BeNull();
        requestCount.Should().Be(0);
    }

    [Fact]
    public async Task UnifiedGetEpisodesAsync_ValidImdbId_IssuesExpectedRequestOnce()
    {
        var requestedUrls = new List<Uri>();
        var provider = CreateUnifiedProvider(request =>
        {
            requestedUrls.Add(request.RequestUri!);
            return JsonResponse(
                """{"Title":"Breaking Bad","TotalSeasons":"0","Response":"True"}""");
        });

        var episodes = await ((IMediaMetadataProvider)provider)
            .GetEpisodesAsync("tt1234567", SortOrder.Airdate);

        episodes.Should().BeEmpty();
        requestedUrls.Should().ContainSingle();
        requestedUrls[0].Query.Should().Contain("i=tt1234567")
            .And.Contain("type=series")
            .And.Contain("plot=full");
    }

    [Fact]
    public async Task GetEpisodeAsync_TitleSeasonEpisode_MapsSingleEpisode()
    {
        string? requestedUrl = null;
        var provider = CreateProvider(
            request =>
            {
                requestedUrl = request.RequestUri!.ToString();
                return JsonResponse("""
                    {"title":"Pilot","released":"2008-01-20","season":"1","episode":"1","seriesID":"tt0903747",
                     "imdbID":"tt0959621","runtime":"58 min","imdbRating":"8.9","plot":"Walt makes a plan.","response":"True"}
                    """);
            });

        var episode = await provider.GetEpisodeAsync("Breaking Bad", 1, 1);

        episode.Should().NotBeNull();
        episode!.Title.Should().Be("Pilot");
        episode.ProviderId.Should().Be("tt0959621");
        episode.Runtime.Should().Be(58);
        episode.Rating.Should().Be(8.9);
        episode.Overview.Should().Be("Walt makes a plan.");
        requestedUrl.Should().Contain("t=Breaking Bad")
            .And.Contain("Season=1")
            .And.Contain("Episode=1");
    }

    [Fact]
    public async Task SearchAsync_RequestLimitReached_ReturnsEmpty()
    {
        var provider = CreateProvider(
            """{"Response":"False","Error":"Request limit reached!"}""");

        var results = await provider.SearchAsync("The Matrix");

        results.Should().BeEmpty();
    }

    [Theory]
    [InlineData("tt0133093", true)]
    [InlineData("Q83495", false)]
    [InlineData("133093", false)]
    [InlineData("tt", false)]
    public void TryCreateMovieFromId_AcceptsOnlyImdbNamespace(
        string identifier,
        bool expected)
    {
        var provider = CreateProvider("{}");

        var accepted = provider.TryCreateMovieFromId(
            "The Matrix",
            1999,
            identifier,
            out var movie);

        accepted.Should().Be(expected);
        if (expected)
            movie.Should().Be(new Movie("The Matrix", 1999, ImdbId: identifier));
    }

    private static OmdbMovieProvider CreateProvider(string content)
        => CreateProvider(_ => JsonResponse(content));

    private static OmdbMovieProvider CreateProvider(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
                responseFactory(request));
        var http = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        return new OmdbMovieProvider(
            http,
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                OmdbApiKey = "test-key",
                OmdbBaseUrl = "https://www.omdbapi.com",
                Language = "en"
            },
            NullLogger<OmdbMovieProvider>.Instance);
    }

    private static OmdbMetadataProvider CreateUnifiedProvider(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory,
        ILogger<OmdbMovieProvider>? logger = null)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
                responseFactory(request));
        var http = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        return new OmdbMetadataProvider(
            http,
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                OmdbApiKey = "test-key",
                OmdbBaseUrl = "https://www.omdbapi.com",
                Language = "en"
            },
            logger ?? NullLogger<OmdbMovieProvider>.Instance);
    }

    private static HttpResponseMessage JsonResponse(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
}
