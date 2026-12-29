using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Http;

public sealed partial class MediaMatchHttpClientTests
{
    private record TestPayload(string Name, int Value);

    private static MediaMatchHttpClient CreateClient(HttpMessageHandler handler, int maxRetries = 3)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://test.local") };
        return new MediaMatchHttpClient(httpClient, NullLogger<MediaMatchHttpClient>.Instance, maxRetries);
    }

    private sealed class CollectingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Exhausted429_RecordsOnlyForCaptureScope(
        bool captureUnavailable)
    {
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var httpClient = new HttpClient(handler.Object, disposeHandler: false);
        var diagnostics = new ProviderFailureDiagnostics();
        var sut = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0,
            failureDiagnostics: diagnostics,
            providerName: "test-provider");
        using var scope = diagnostics.BeginScope(captureUnavailable);

        var result = await sut.GetAsync<TestPayload>("https://test.local/api");

        result.Should().BeNull();
        scope.Failures.Should().HaveCount(captureUnavailable ? 1 : 0);
        if (captureUnavailable)
        {
            scope.Failures.Should().ContainSingle(failure =>
                failure.ProviderName == "test-provider" &&
                failure.Kind == ProviderFailureKind.Unavailable &&
                failure.HttpStatusCode == HttpStatusCode.TooManyRequests);
        }
    }

    private static Mock<HttpMessageHandler> CreateMockHandler(HttpStatusCode statusCode, object? content = null)
    {
        var mock = new Mock<HttpMessageHandler>();
        var response = new HttpResponseMessage(statusCode);
        if (content is not null)
            response.Content = JsonContent.Create(content);

        mock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(response);

        return mock;
    }

    [Fact]
    public async Task GetAsync_SuccessfulResponse_DeserializesJson()
    {
        var expected = new TestPayload("test", 42);
        var handler = CreateMockHandler(HttpStatusCode.OK, expected);
        var sut = CreateClient(handler.Object);

        var result = await sut.GetAsync<TestPayload>("https://test.local/api");

        result.Should().NotBeNull();
        result!.Name.Should().Be("test");
        result.Value.Should().Be(42);
    }

    [Fact]
    public async Task GetAsync_ServerError_RetriesAndThrows()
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
                Interlocked.Increment(ref callCount);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            });

        // maxRetries=0 means no retries — throws immediately on first 503
        var sut = CreateClient(handler.Object, maxRetries: 0);

        var act = () => sut.GetAsync<TestPayload>("https://test.local/api");

        await act.Should().ThrowAsync<HttpRequestException>();
        callCount.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_PersistentRateLimit_ConsumesRetryBudget(bool post)
    {
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                if (++attempts > 4)
                    throw new InvalidOperationException("Retry budget was ignored.");
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return response;
            });
        var sut = CreateClient(handler.Object, maxRetries: 2);

        var act = () => post
            ? sut.PostAsync<object, TestPayload>("https://test.local/api", new { value = 1 })
            : sut.GetAsync<TestPayload>("https://test.local/api");

        var result = await act();
        result.Should().BeNull();
        attempts.Should().Be(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_PersistentRateLimit_WithJsonTypeInfo_ConsumesRetryBudget(bool post)
    {
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                if (++attempts > 4)
                    throw new InvalidOperationException("Retry budget was ignored.");
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return response;
            });
        var sut = CreateClient(handler.Object, maxRetries: 2);

        var act = () => post
            ? sut.PostAsync(
                "https://test.local/api",
                new TestPayload("request", 1),
                HttpJsonContext.Default.TestPayload,
                HttpJsonContext.Default.TestPayload)
            : sut.GetAsync(
                "https://test.local/api",
                HttpJsonContext.Default.TestPayload);

        var result = await act();
        result.Should().BeNull();
        attempts.Should().Be(3);
    }

    [Fact]
    public async Task GetAsync_TooManyRequests_BacksOff()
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
                if (callCount == 1)
                {
                    var response429 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    response429.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                    return response429;
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TestPayload("recovered", 1))
                };
            });

        var sut = CreateClient(handler.Object, maxRetries: 1);

        var result = await sut.GetAsync<TestPayload>("https://test.local/api");

        result.Should().NotBeNull();
        result!.Name.Should().Be("recovered");
        callCount.Should().Be(2);
    }

    [Fact]
    public async Task PostAsync_SuccessfulResponse_DeserializesJson()
    {
        var request = new TestPayload("req", 1);
        var expected = new TestPayload("resp", 2);
        var handler = CreateMockHandler(HttpStatusCode.OK, expected);
        var sut = CreateClient(handler.Object);

        var result = await sut.PostAsync<TestPayload, TestPayload>("https://test.local/api", request);

        result.Should().NotBeNull();
        result!.Name.Should().Be("resp");
        result.Value.Should().Be(2);
    }

    [Fact]
    public async Task GetAsync_CancellationRequested_ThrowsTaskCanceled()
    {
        var handler = CreateMockHandler(HttpStatusCode.OK, new TestPayload("x", 0));
        var sut = CreateClient(handler.Object);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => sut.GetAsync<TestPayload>("https://test.local/api", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetAsync_NonTransientError_ThrowsImmediately()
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
                Interlocked.Increment(ref callCount);
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            });

        var sut = CreateClient(handler.Object, maxRetries: 3);

        var act = () => sut.GetAsync<TestPayload>("https://test.local/api");

        await act.Should().ThrowAsync<HttpRequestException>();
        // Non-transient errors should not retry
        callCount.Should().Be(1);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SendAsync_LongRetryAfter_ClampsDeltaAndDateUsingFakeTime(bool post, bool useDate)
    {
        var time = new FakeTimeProvider();
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                if (++attempts == 1)
                {
                    var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    response.Headers.RetryAfter = useDate
                        ? new System.Net.Http.Headers.RetryConditionHeaderValue(time.GetUtcNow().AddHours(1))
                        : new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
                    return response;
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TestPayload("recovered", attempts))
                };
            });
        var sut = new MediaMatchHttpClient(new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance, 1, time,
            maxRetryDelay: TimeSpan.FromSeconds(3));

        var operation = post
            ? sut.PostAsync<object, TestPayload>("https://test.local/api", new { value = 1 })
            : sut.GetAsync<TestPayload>("https://test.local/api");
        time.Advance(TimeSpan.FromSeconds(2));
        attempts.Should().Be(1);
        operation.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(1));

        var result = await operation.WaitAsync(TimeSpan.FromSeconds(60));
        result!.Name.Should().Be("recovered");
        attempts.Should().Be(2);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SendAsync_RetryDelay_ObservesTotalDeadlineAndCallerCancellation(bool post, bool callerCancels)
    {
        var time = new FakeTimeProvider();
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                attempts++;
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromDays(1));
                return response;
            });
        var sut = new MediaMatchHttpClient(new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance, 10, time,
            operationTimeout: TimeSpan.FromSeconds(2));
        using var cancellation = new CancellationTokenSource();

        var operation = post
            ? sut.PostAsync<object, TestPayload>("https://test.local/api", new { value = 1 }, cancellation.Token)
            : sut.GetAsync<TestPayload>("https://test.local/api", cancellation.Token);
        if (callerCancels)
            cancellation.Cancel();
        else
            time.Advance(TimeSpan.FromSeconds(2));

        var act = () => operation.WaitAsync(TimeSpan.FromSeconds(60));
        if (callerCancels)
            await act.Should().ThrowAsync<OperationCanceledException>();
        else
            (await act.Should().ThrowAsync<HttpRequestException>()).WithInnerException<TimeoutException>();
        attempts.Should().Be(1);
    }

    [Fact]
    public async Task GetAsync_PastRetryAfterDate_RetriesWithoutWaiting()
    {
        var time = new FakeTimeProvider();
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                if (++attempts > 1)
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new TestPayload("past", 1))
                    };
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(time.GetUtcNow().AddMinutes(-1));
                return response;
            });
        var sut = new MediaMatchHttpClient(new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance, 1, time);

        var result = await sut.GetAsync<TestPayload>("https://test.local/api").WaitAsync(TimeSpan.FromSeconds(60));

        result!.Name.Should().Be("past");
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task InfrastructureRegistration_UsesConfiguredRetryBudget()
    {
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                attempts++;
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return response;
            });
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler.Object));
        var services = new ServiceCollection();
        services.AddMediaMatchInfrastructure(new ApiConfiguration { MaxRetries = 0, TimeoutSeconds = 2 });
        services.AddSingleton(factory.Object);
        using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<MediaMatchHttpClient>()
            .GetAsync<TestPayload>("https://test.local/api");

        result.Should().BeNull();
        attempts.Should().Be(1);
    }

    [Fact]
    public async Task InfrastructureRegistration_UsesConfiguredTotalTimeout()
    {
        var time = new FakeTimeProvider();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage _, CancellationToken token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler.Object));
        var services = new ServiceCollection();
        services.AddMediaMatchInfrastructure(new ApiConfiguration { TimeoutSeconds = 2 });
        services.AddSingleton(factory.Object);
        services.AddSingleton<TimeProvider>(time);
        using var provider = services.BuildServiceProvider();

        var operation = provider.GetRequiredService<MediaMatchHttpClient>().GetAsync<TestPayload>("https://test.local/api");
        time.Advance(TimeSpan.FromSeconds(1));
        operation.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(1));

        var act = () => operation.WaitAsync(TimeSpan.FromSeconds(60));
        (await act.Should().ThrowAsync<HttpRequestException>()).WithInnerException<TimeoutException>();
    }

    [Fact]
    public async Task InfrastructureRegistration_AniDbUsesConfiguredDeadlineAndRetryBudget()
    {
        var time = new FakeTimeProvider();
        var attempts = 0;
        var firstAttempt = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                attempts++;
                firstAttempt.TrySetResult();
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
                return response;
            });
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler.Object));
        var services = new ServiceCollection();
        services.AddMediaMatchInfrastructure(
            new ApiConfiguration(),
            new AniDbConfiguration
            {
                ClientName = "configured",
                MaxRetries = 5,
                TimeoutSeconds = 2,
                RateLimitIntervalMs = 0
            });
        services.AddSingleton(factory.Object);
        services.AddSingleton<TimeProvider>(time);
        using var provider = services.BuildServiceProvider();

        var operation = provider.GetRequiredService<IAniDbProvider>()
            .GetAnimeEpisodesAsync(987654321);
        await firstAttempt.Task.WaitAsync(TimeSpan.FromSeconds(60));
        time.Advance(TimeSpan.FromSeconds(2));

        var result = await operation.WaitAsync(TimeSpan.FromSeconds(60));
        result.Should().BeEmpty();
        attempts.Should().Be(1);
    }

    [Fact]
    public async Task GetStreamAsync_Persistent429_UsesSharedBoundedRetryBudget()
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
                Interlocked.Increment(ref attempts);
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return response;
            });
        var sut = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance,
            2,
            time,
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(2));

        var operation = sut.GetStreamAsync("https://test.local/file.srt", HttpResponseLimits.Subtitle);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (Volatile.Read(ref attempts) < 3 &&
               !operation.IsCompleted &&
               DateTime.UtcNow < deadline)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(TimeSpan.FromMilliseconds(1));
        }

        (await operation.WaitAsync(TimeSpan.FromSeconds(60))).Should().BeNull();
        attempts.Should().Be(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_MixedTransientAndRateLimitFailures_ShareOneBudget(bool post)
    {
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(++attempts switch
            {
                1 => HttpStatusCode.ServiceUnavailable,
                2 => HttpStatusCode.TooManyRequests,
                _ => HttpStatusCode.GatewayTimeout
            }));
        var sut = new MediaMatchHttpClient(new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance, 2, maxRetryDelay: TimeSpan.Zero);

        var act = () => post
            ? sut.PostAsync<object, TestPayload>("https://test.local/api", new { value = 1 })
            : sut.GetAsync<TestPayload>("https://test.local/api");

        var exception = await act.Should().ThrowAsync<HttpRequestException>();
        exception.Which.StatusCode.Should().Be(HttpStatusCode.GatewayTimeout);
        attempts.Should().Be(3);
    }

    [Fact]
    public async Task GetAsync_Retries_ObeySlidingWindowRateLimit()
    {
        var time = new FakeTimeProvider();
        var attempts = 0;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => ++attempts <= 38
                ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TestPayload("throttled", attempts))
                });
        var sut = new MediaMatchHttpClient(new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance, 38, time, maxRetryDelay: TimeSpan.Zero);

        var operation = sut.GetAsync<TestPayload>("https://test.local/api");
        attempts.Should().Be(38);
        time.Advance(TimeSpan.FromSeconds(9));
        attempts.Should().Be(38);
        operation.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(1));

        var result = await operation.WaitAsync(TimeSpan.FromSeconds(60));
        result!.Value.Should().Be(39);
        attempts.Should().Be(39);
    }

    [Fact]
    public async Task GetAsync_RateLimitLog_RedactsQueryCredentials()
    {
        const string markerSecret = "SYNTHETIC_TMDB_KEY";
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
                if (callCount == 1)
                {
                    var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter =
                        new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                    return limited;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new TestPayload("safe", 1))
                };
            });
        var logger = new CollectingLogger<MediaMatchHttpClient>();
        var sut = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            logger,
            maxRetries: 1);

        await sut.GetAsync<TestPayload>(
            $"https://test.local/search?api_key={markerSecret}&query=movie");

        string.Join('\n', logger.Messages).Should().NotContain(markerSecret);
        string.Join('\n', logger.Messages).Should().Contain("https://test.local/search");
    }

    [Theory]
    [InlineData("""Authorization: Bearer SYNTHETIC_TOKEN""")]
    [InlineData("""{"apikey":"SYNTHETIC_TOKEN"}""")]
    public void SensitiveDataRedactor_RedactText_MasksWholeCredential(string value)
    {
        var redacted = SensitiveDataRedactor.RedactText(value);

        redacted.Should().NotContain("SYNTHETIC_TOKEN");
        redacted.Should().Contain("****");
    }

    [Fact]
    public async Task RealShapedHeadersAndUrls_DoNotLeakIntoHttpLogsOrExceptions()
    {
        const string marker = "MARKER-SECRET-1234";
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    ReasonPhrase =
                        $"Provider rejected https://test.local/resource?api_key={marker}"
                };
                return response;
            });

        var logger = new CollectingLogger<MediaMatchHttpClient>();
        var sut = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            logger,
            maxRetries: 0);
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {marker}",
            ["apikey"] = marker,
            ["Api-Key"] = marker
        };

        var act = () => sut.GetAsync<TestPayload>(
            $"https://test.local/search?api_key={marker}&title=movie",
            headers);

        var exception = await act.Should().ThrowAsync<HttpRequestException>();
        var captured = string.Join(
            '\n',
            logger.Messages,
            exception.Which.Message,
            exception.Which.ToString());

        captured.Should().NotContain(marker);
        captured.Should().Contain("test.local");
    }

    [Fact]
    public async Task TimeoutExceptionContainingRealUrl_DoesNotLeakMarker()
    {
        const string marker = "MARKER-SECRET-1234";
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException(
                $"Timed out at https://test.local/search?api_key={marker}&provider=tmdb"));

        var logger = new CollectingLogger<MediaMatchHttpClient>();
        var sut = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            logger,
            maxRetries: 0);

        var act = () => sut.GetAsync<TestPayload>(
            $"https://test.local/search?api_key={marker}&provider=tmdb");

        var exception = await act.Should().ThrowAsync<HttpRequestException>();
        string.Join(
                '\n',
                logger.Messages,
                exception.Which.Message,
                exception.Which.ToString())
            .Should()
            .NotContain(marker);
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(TestPayload))]
    private partial class HttpJsonContext : JsonSerializerContext;
}
