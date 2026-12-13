using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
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
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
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
}
