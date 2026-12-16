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

public sealed class OmdbMovieProviderB1RegressionTests
{
    [Theory]
    [InlineData("TT0944947")]
    [InlineData(" tt0944947 ")]
    public async Task SeriesExactIdPath_NonCanonicalId_UsesCanonicalIdentityAndRequest(
        string providerId)
    {
        var requestedUrls = new List<Uri>();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                requestedUrls.Add(request.RequestUri!);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"Title":"Game of Thrones","TotalSeasons":"0","Response":"True"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            });
        var provider = new OmdbMetadataProvider(
            new MediaMatchHttpClient(
                new HttpClient(handler.Object),
                NullLogger<MediaMatchHttpClient>.Instance,
                maxRetries: 0),
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                OmdbApiKey = "test-key",
                OmdbBaseUrl = "https://www.omdbapi.com",
                Language = "en"
            },
            NullLogger<OmdbMovieProvider>.Instance);

        provider.TryCreateSeriesFromId(
            "Game of Thrones",
            providerId,
            out var series).Should().BeTrue();

        series.ProviderId.Should().Be("tt0944947");
        series.ExternalIds.Should().NotBeNull();
        series.ExternalIds!.ImdbId.Should().Be("tt0944947");
        var episodes = await ((IEpisodeProvider)provider).GetEpisodesAsync(
            series,
            SortOrder.Airdate);

        episodes.Should().BeEmpty();
        requestedUrls.Should().ContainSingle();
        requestedUrls[0].Query.Should()
            .Contain("i=tt0944947")
            .And.NotContain(providerId);
    }

    [Theory]
    [InlineData("TT0944947")]
    [InlineData(" tt0944947 ")]
    public async Task SeriesEpisodePath_NonCanonicalProviderId_UsesCanonicalRequest(
        string providerId)
    {
        Uri? requestedUrl = null;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                requestedUrl = request.RequestUri;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"Title":"Game of Thrones","TotalSeasons":"0","Response":"True"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            });
        var provider = new OmdbMetadataProvider(
            new MediaMatchHttpClient(
                new HttpClient(handler.Object),
                NullLogger<MediaMatchHttpClient>.Instance,
                maxRetries: 0),
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                OmdbApiKey = "test-key",
                OmdbBaseUrl = "https://www.omdbapi.com",
                Language = "en"
            },
            NullLogger<OmdbMovieProvider>.Instance);
        var series = new SearchResult(
            "Game of Thrones",
            0,
            ProviderId: providerId);

        var episodes = await ((IEpisodeProvider)provider).GetEpisodesAsync(
            series,
            SortOrder.Airdate);

        episodes.Should().BeEmpty();
        requestedUrl.Should().NotBeNull();
        requestedUrl!.Query.Should()
            .Contain("i=tt0944947")
            .And.NotContain(providerId);
    }

    [Fact]
    public async Task ExactIdPaths_UppercaseUnpaddedIds_NormalizeForMovieAndSeries()
    {
        var requestedUrls = new List<Uri>();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                var requestUri = request.RequestUri!;
                requestedUrls.Add(requestUri);
                var content = requestUri.Query.Contains("type=series")
                    ? """{"Title":"Breaking Bad","imdbID":"tt7654321","Response":"True"}"""
                    : """{"Title":"Example Movie","Year":"2026","imdbID":"tt7654321","Response":"True"}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        content,
                        Encoding.UTF8,
                        "application/json")
                };
            });
        var provider = new OmdbMovieProvider(
            new MediaMatchHttpClient(
                new HttpClient(handler.Object),
                NullLogger<MediaMatchHttpClient>.Instance,
                maxRetries: 0),
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                OmdbApiKey = "test-key",
                OmdbBaseUrl = "https://www.omdbapi.com",
                Language = "en"
            },
            NullLogger<OmdbMovieProvider>.Instance);

        provider.TryCreateMovieFromId(
            "Example Movie",
            2026,
            "TT7654321",
            out var movie).Should().BeTrue();
        movie.ImdbId.Should().Be("tt7654321");
        var movieInfo = await provider.GetMovieInfoAsync(movie);
        var seriesInfo = await provider.GetSeriesInfoAsync("TT7654321");

        movieInfo.ImdbId.Should().Be("tt7654321");
        seriesInfo.Should().NotBeNull();
        seriesInfo!.Id.Should().Be("tt7654321");
        seriesInfo.ExternalIds!.ImdbId.Should().Be("tt7654321");
        requestedUrls.Should().HaveCount(2);
        requestedUrls.Should().OnlyContain(uri =>
            uri.Query.Contains("i=tt7654321", StringComparison.Ordinal));
    }
}
