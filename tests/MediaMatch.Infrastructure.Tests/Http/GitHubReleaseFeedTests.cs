using System.Net;
using FluentAssertions;
using MediaMatch.Infrastructure.Http;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Http;

public sealed class GitHubReleaseFeedTests
{
    [Fact]
    public async Task GetLatestAsync_StableRelease_MapsTagUrlAndUserAgent()
    {
        HttpRequestMessage? sent = null;
        var feed = CreateFeed(
            HttpStatusCode.OK,
            """{"tag_name":"v1.2.0","html_url":"https://example.test/r/1.2.0","published_at":"2026-12-01T00:00:00Z","draft":false,"prerelease":false}""",
            request => sent = request,
            userAgentProduct: "MediaMatch-GUI");

        var release = await feed.GetLatestAsync();

        release.Should().NotBeNull();
        release!.Version.Should().Be("1.2.0");
        release.TagName.Should().Be("v1.2.0");
        release.Url.Should().Be("https://example.test/r/1.2.0");
        release.PublishedAt.Should().Be(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        sent!.Method.Should().Be(HttpMethod.Get);
        sent.Headers.UserAgent.ToString().Should().StartWith("MediaMatch-GUI/");
    }

    [Theory]
    [InlineData("""{"tag_name":"v2.0.0-rc.1","prerelease":true}""")]
    [InlineData("""{"tag_name":"v2.0.0-rc.1","prerelease":false}""")]
    [InlineData("""{"tag_name":"nightly"}""")]
    [InlineData("""{"tag_name":"v2.0.0","draft":true}""")]
    [InlineData("""{"tag_name":""}""")]
    public async Task GetLatestAsync_NonStableOrMissingTag_ReturnsNull(string body)
    {
        var feed = CreateFeed(HttpStatusCode.OK, body);

        (await feed.GetLatestAsync()).Should().BeNull();
    }

    [Fact]
    public async Task GetLatestAsync_NotFound_ReturnsNull()
    {
        var feed = CreateFeed(HttpStatusCode.NotFound, "{}");

        (await feed.GetLatestAsync()).Should().BeNull();
    }

    [Fact]
    public async Task GetLatestAsync_ServerError_ThrowsHttpRequestException()
    {
        var feed = CreateFeed(HttpStatusCode.ServiceUnavailable, "{}");

        await feed.Invoking(subject => subject.GetLatestAsync())
            .Should().ThrowAsync<HttpRequestException>();
    }

    private static GitHubReleaseFeed CreateFeed(
        HttpStatusCode status,
        string body,
        Action<HttpRequestMessage>? capture = null,
        string userAgentProduct = "MediaMatch-CLI")
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) => capture?.Invoke(request))
            .ReturnsAsync(() => new HttpResponseMessage(status) { Content = new StringContent(body) });
        return new GitHubReleaseFeed(
            new HttpClient(handler.Object),
            new Uri("https://example.test/releases/latest"),
            userAgentProduct);
    }
}
