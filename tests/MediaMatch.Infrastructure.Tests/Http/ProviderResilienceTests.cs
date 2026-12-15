using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Http;

public sealed class ProviderResilienceTests
{
    [Fact]
    public async Task NamedClient_429RetryAfter_RetriesAfterAdvertisedDelay()
    {
        var time = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                attempts++;
                if (attempts == 1)
                {
                    var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter =
                        new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                    return limited;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"ok":true}""",
                        Encoding.UTF8,
                        "application/json")
                };
            });
        var client = CreateNamedClient(
            ProviderHttpClientNames.Tmdb,
            handler.Object,
            time);

        var request = client.GetAsync("https://test.local");
        await WaitUntilAsync(() => attempts == 1);
        request.IsCompleted.Should().BeFalse();

        time.Advance(TimeSpan.FromSeconds(1.99));
        await Task.Yield();
        request.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromMilliseconds(10));

        (await request).StatusCode.Should().Be(HttpStatusCode.OK);
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task NamedClient_429XRateLimitResetEpoch_RetriesAtReset()
    {
        var time = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                attempts++;
                var response = attempts == 1
                    ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    : new HttpResponseMessage(HttpStatusCode.OK);
                if (attempts == 1)
                {
                    response.Headers.TryAddWithoutValidation(
                        "X-RateLimit-Reset",
                        (time.GetUtcNow().ToUnixTimeSeconds() + 3).ToString(
                            System.Globalization.CultureInfo.InvariantCulture));
                }
                return response;
            });
        var client = CreateNamedClient(
            ProviderHttpClientNames.AniList,
            handler.Object,
            time);

        var request = client.GetAsync("https://test.local");
        await WaitUntilAsync(() => attempts == 1);
        time.Advance(TimeSpan.FromSeconds(3));

        (await request).StatusCode.Should().Be(HttpStatusCode.OK);
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task FactoryBackedWrapper_ExhaustedRetries_ReturnsEmpty()
    {
        var time = new FakeTimeProvider();
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                attempts++;
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return response;
            });
        var named = CreateNamedClient(
            ProviderHttpClientNames.Jikan,
            handler.Object,
            time);
        var wrapper = new MediaMatchHttpClient(
            named,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0,
            time,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            useInternalTransportPolicies: false);

        var request = wrapper.GetAsync<Dictionary<string, string>>("https://test.local");
        for (var index = 0; index < 3 && !request.IsCompleted; index++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        (await request.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeNull();
        attempts.Should().Be(2);
    }

    [Fact]
    public void GetRetryDelay_RetryAfterAndReset_AreClampedToTimeout()
    {
        var time = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter =
            new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));

        ProviderHttpClients.GetRetryDelay(
            response,
            0,
            time,
            TimeSpan.FromSeconds(10))
            .Should().Be(TimeSpan.FromSeconds(10));

        response.Headers.RetryAfter = null;
        response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", "9999999999");
        ProviderHttpClients.GetRetryDelay(
            response,
            0,
            time,
            TimeSpan.FromSeconds(10))
            .Should().Be(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void GetUserAgent_InformationalVersion_IsFreeOfSourceRevision()
    {
        ProviderHttpClients.GetUserAgent()
            .Should()
            .StartWith("MediaMatch/")
            .And
            .EndWith("(https://github.com/swigerb/MediaMatch)")
            .And
            .NotContain("+");
    }

    [Fact]
    public void IsRetryable_Post_OnlyAllowsAniList()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        ProviderHttpClients.IsRetryable(
            ProviderHttpClientNames.AniList,
            HttpMethod.Post,
            response,
            null).Should().BeTrue();
        ProviderHttpClients.IsRetryable(
            ProviderHttpClientNames.Tvdb,
            HttpMethod.Post,
            response,
            null).Should().BeFalse();
    }

    private static HttpClient CreateNamedClient(
        string provider,
        HttpMessageHandler handler,
        TimeProvider timeProvider)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(timeProvider);
        services.AddProviderHttpClients(new ApiConfiguration
        {
            MaxRetries = 1,
            TimeoutSeconds = 30
        });
        services.AddHttpClient(provider)
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider()
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(provider);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate())
        {
            await Task.Delay(1, timeout.Token);
        }
    }
}
