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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class OmdbMovieProviderTests
{
    [Fact]
    public void TryCreateMovieFromId_UppercaseUnpaddedImdbId_NormalizesIdentity()
    {
        var provider = CreateProvider(
            """{"Search":[{"Title":"The Matrix","Year":"1999","imdbID":"tt0133093"}],"Response":"True"}""");

        var created = provider.TryCreateMovieFromId(
            "The Matrix",
            1999,
            "TT0133093",
            out var movie);

        created.Should().BeTrue();
        movie.ImdbId.Should().Be("tt0133093");
    }

    [Fact]
    public async Task UnifiedGetEpisodesAsync_UppercaseUnpaddedImdbId_NormalizesRequest()
    {
        string? requestedUrl = null;
        var provider = CreateUnifiedProvider(request =>
        {
            requestedUrl = request.RequestUri!.ToString();
            return JsonResponse(
                """{"Title":"Breaking Bad","TotalSeasons":"0","Response":"True"}""");
        });

        var episodes = await ((IMediaMetadataProvider)provider)
            .GetEpisodesAsync("TT1234567", SortOrder.Airdate);

        episodes.Should().BeEmpty();
        requestedUrl.Should().Contain("i=tt1234567");
    }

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
                return JsonResponse(
                    """{"Title":"Pilot","Released":"2008-01-20","Season":"1","Episode":"1","SeriesID":"tt0903747","imdbID":"tt0959621","Response":"True"}""");
            });

        var episode = await provider.GetEpisodeAsync("Breaking Bad", 1, 1);

        episode.Should().NotBeNull();
        episode!.Title.Should().Be("Pilot");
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
        return new OmdbMetadataProvider(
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

    private static HttpResponseMessage JsonResponse(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
}
