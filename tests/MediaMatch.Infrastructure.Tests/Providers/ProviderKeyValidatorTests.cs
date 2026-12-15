using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Providers;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class ProviderKeyValidatorTests
{
    [Theory]
    [InlineData("tmdb")]
    [InlineData("tvdb")]
    [InlineData("opensubtitles")]
    public async Task ValidateAsync_SuccessResponse_ReturnsValid(string providerId)
    {
        var validator = CreateValidator(HttpStatusCode.OK, "{}");

        var result = await validator.ValidateAsync(providerId, "typed-key", "typed-pin");

        result.Status.Should().Be(ProviderKeyValidationStatus.Valid);
        result.Message.Should().Be("Valid");
    }

    [Theory]
    [InlineData("tmdb")]
    [InlineData("tvdb")]
    [InlineData("opensubtitles")]
    public async Task ValidateAsync_UnauthorizedResponse_ReturnsInvalidKey(
        string providerId)
    {
        var validator = CreateValidator(HttpStatusCode.Unauthorized, "{}");

        var result = await validator.ValidateAsync(providerId, "typed-key");

        result.Status.Should().Be(ProviderKeyValidationStatus.InvalidKey);
        result.Message.Should().Be("Invalid key");
    }

    [Fact]
    public async Task ValidateAsync_OmdbInvalidApiKeyBody_ReturnsInvalidKey()
    {
        var validator = CreateValidator(
            HttpStatusCode.OK,
            """{"Response":"False","Error":"Invalid API key!"}""");

        var result = await validator.ValidateAsync("omdb", "typed-key");

        result.Status.Should().Be(ProviderKeyValidationStatus.InvalidKey);
        result.Message.Should().Be("Invalid key");
    }

    [Fact]
    public async Task ValidateAsync_OmdbSuccessfulBody_ReturnsValid()
    {
        var validator = CreateValidator(
            HttpStatusCode.OK,
            """{"Title":"The Matrix","Response":"True"}""");

        var result = await validator.ValidateAsync("omdb", "typed-key");

        result.Status.Should().Be(ProviderKeyValidationStatus.Valid);
    }

    [Fact]
    public async Task ValidateAsync_Timeout_ReturnsUnavailableWithoutEchoingSecret()
    {
        const string marker = "UNIQUE-VALIDATOR-SECRET";
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
        var validator = CreateValidator(handler.Object, TimeSpan.FromMilliseconds(20));

        var result = await validator.ValidateAsync("tmdb", marker);

        result.Status.Should().Be(ProviderKeyValidationStatus.Unavailable);
        result.Message.Should().Be("Couldn't reach provider");
        result.ToString().Should().NotContain(marker);
    }

    private static ProviderKeyValidator CreateValidator(
        HttpStatusCode statusCode,
        string body) =>
        CreateValidator(CreateHandler(statusCode, body).Object);

    private static ProviderKeyValidator CreateValidator(
        HttpMessageHandler handler,
        TimeSpan? timeout = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(value => value.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(handler, disposeHandler: false));
        return new ProviderKeyValidator(
            factory.Object,
            new ApiConfiguration(),
            timeout);
    }

    private static Mock<HttpMessageHandler> CreateHandler(
        HttpStatusCode statusCode,
        string body)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        return handler;
    }
}
