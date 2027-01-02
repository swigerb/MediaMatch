using System.Diagnostics;
using System.Net;
using System.Threading.Channels;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Tests.Caching;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class AniDbProviderTests
{
    private static AniDbConfiguration CreateDefaultConfig() => new()
    {
        BaseUrl = "http://api.anidb.test/httpapi",
        ClientName = "testclient",
        ClientVersion = 1,
        ProtocolVersion = 1,
        RateLimitIntervalMs = 0, // no delay in tests
        MaxRetries = 0,
        TimeoutSeconds = 5
    };

    private static (AniDbProvider provider, Mock<HttpMessageHandler> handler) CreateProvider(
        HttpStatusCode statusCode = HttpStatusCode.OK, string content = "<anime/>")
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content)
            });

        var httpClient = new MediaMatchHttpClient(
            new HttpClient(handler.Object)
            {
                BaseAddress = new Uri("http://api.anidb.test/")
            },
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        var cache = MetadataCacheTestFactory.Create();
        var provider = new AniDbProvider(httpClient, cache, CreateDefaultConfig(), NullLogger<AniDbProvider>.Instance);
        return (provider, handler);
    }

    [Fact]
    public void Name_ShouldBeAniDB()
    {
        var (provider, _) = CreateProvider();
        provider.Name.Should().Be("AniDB");
    }

    [Fact]
    public async Task SearchAnimeAsync_ConfiguredClient_RemainsDisabledWithoutTitleIndex()
    {
        var xml = @"<animetitles>
            <anime id=""1"">
                <title type=""main"">Cowboy Bebop</title>
                <title type=""official"">カウボーイビバップ</title>
            </anime>
            <anime id=""2"">
                <title type=""main"">Trigun</title>
            </anime>
        </animetitles>";

        var (provider, handler) = CreateProvider(content: xml);
        var results = await provider.SearchAnimeAsync("Cowboy Bebop");

        results.Should().BeEmpty();
        handler.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SearchAnimeAsync_EmptyResponse_ReturnsEmpty()
    {
        var (provider, _) = CreateProvider(content: "<anime/>");
        var results = await provider.SearchAnimeAsync("Nothing");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAnimeAsync_UnconfiguredClient_MakesNoRequest()
    {
        var (provider, handler) = CreateProvider();
        provider = new AniDbProvider(
            CreateHttpClient(handler.Object, new AniDbConfiguration { ClientName = string.Empty }),
            MetadataCacheTestFactory.Create(),
            new AniDbConfiguration { ClientName = string.Empty },
            NullLogger<AniDbProvider>.Instance);

        var results = await provider.SearchAnimeAsync("Cowboy Bebop");

        results.Should().BeEmpty();
        handler.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SearchAnimeAsync_ErrorElement_ReturnsEmpty()
    {
        var xml = "<anime><error>Banned</error></anime>";
        var (provider, _) = CreateProvider(content: xml);
        var results = await provider.SearchAnimeAsync("Test");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_ParsesRegularAndSpecialEpisodes()
    {
        var xml = @"<anime>
            <title type=""main"">Cowboy Bebop</title>
            <episode id=""1042"">
                <epno type=""1"">1</epno>
                <title xml:lang=""en"">Asteroid Blues</title>
                <airdate>1998-10-24</airdate>
                <length>25</length>
                <rating>8.7</rating>
                <summary>A bounty on Mars.</summary>
            </episode>
            <episode>
                <epno type=""1"">2</epno>
                <title xml:lang=""en"">Stray Dog Strut</title>
            </episode>
            <episode>
                <epno type=""2"">S1</epno>
                <title>Special 1</title>
            </episode>
            <episode>
                <epno type=""3"">C1</epno>
                <title>Credit</title>
            </episode>
        </anime>";

        var (provider, _) = CreateProvider(content: xml);
        var episodes = await provider.GetAnimeEpisodesAsync(1);

        // Should include regular + special, skip credits (type=3)
        episodes.Should().HaveCount(3);
        episodes[0].Season.Should().Be(0); // Special first (sorted by season)
        episodes[1].Season.Should().Be(1);
        episodes[1].EpisodeNumber.Should().Be(1);
        episodes[1].Title.Should().Be("Asteroid Blues");
        episodes[1].AbsoluteNumber.Should().Be(1);
        episodes[1].Runtime.Should().Be(25);
        episodes[1].Rating.Should().Be(8.7);
        episodes[1].Overview.Should().Be("A bounty on Mars.");
        episodes[1].ProviderId.Should().Be("1042");
        episodes[2].Rating.Should().BeNull();
    }

    [Fact]
    public async Task GetAnimeInfoAsync_ParsesSeriesInfo()
    {
        var xml = @"<anime>
            <title type=""main"">Cowboy Bebop</title>
            <title type=""official"">カウボーイビバップ</title>
            <description>See you space cowboy</description>
            <startdate>1998-04-03</startdate>
            <enddate>1999-04-24</enddate>
            <episodecount>26</episodecount>
            <type>TV Series</type>
            <ratings><permanent count=""320"">8.5</permanent></ratings>
            <tag><name>action</name></tag>
            <tag><name>sci-fi</name></tag>
        </anime>";

        var (provider, _) = CreateProvider(content: xml);
        var info = await provider.GetAnimeInfoAsync(42);

        info.Name.Should().Be("Cowboy Bebop");
        info.Overview.Should().Be("See you space cowboy");
        info.Status.Should().Be("TV Series");
        info.MediaType.Should().Be("TV Series");
        info.EpisodeCount.Should().Be(26);
        info.YearRange.Should().Be("1998\u20131999");
        info.Votes.Should().Be(320);
        info.Rating.Should().Be(8.5);
        info.Genres.Should().Contain("action");
        info.AliasNames.Should().Contain("カウボーイビバップ");
    }

    [Fact]
    public async Task GetAnimeInfoAsync_NullResponse_Throws()
    {
        var (provider, _) = CreateProvider(content: "");
        await provider.Invoking(p => p.GetAnimeInfoAsync(999))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task SearchAsync_DoesNotInventTitleLookupEndpoint()
    {
        var xml = @"<animetitles><anime id=""10""><title type=""main"">Test</title></anime></animetitles>";
        var (provider, handler) = CreateProvider(content: xml);
        var results = await provider.SearchAsync("Test");
        results.Should().BeEmpty();
        handler.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetEpisodesAsync_DelegatesTo_GetAnimeEpisodesAsync()
    {
        var xml = @"<anime>
            <title type=""main"">Test</title>
            <episode><epno type=""1"">1</epno><title>Ep1</title></episode>
        </anime>";
        var (provider, _) = CreateProvider(content: xml);
        var searchResult = new SearchResult("Test", 1);
        var episodes = await provider.GetEpisodesAsync(searchResult);
        episodes.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_HttpFailure_WithMaxRetriesZero_Throws()
    {
        var (provider, _) = CreateProvider(HttpStatusCode.InternalServerError, "error");
        await provider.Invoking(p => p.GetAnimeEpisodesAsync(1))
            .Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task SearchAnimeAsync_DisabledPath_MakesNoCachedRequest()
    {
        var xml = @"<animetitles><anime id=""1""><title type=""main"">Cached</title></anime></animetitles>";
        var (provider, handler) = CreateProvider(content: xml);

        var first = await provider.SearchAnimeAsync("Cached");
        var second = await provider.SearchAnimeAsync("Cached");

        first.Should().BeEmpty();
        second.Should().BeEmpty();
        handler.Protected()
            .Verify("SendAsync", Times.Never(),
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_RateLimited_UsesOneInitialAttemptAndConfiguredRetries()
    {
        var config = CreateDefaultConfig();
        config.MaxRetries = 2;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return response;
            });
        var provider = new AniDbProvider(
            CreateHttpClient(handler.Object, config),
            MetadataCacheTestFactory.Create(),
            config,
            NullLogger<AniDbProvider>.Instance);

        var result = await provider.GetAnimeEpisodesAsync(1);

        result.Should().BeEmpty();
        handler.Protected().Verify(
            "SendAsync",
            Times.Exactly(3),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_RetryAfter_RateLimitsEveryAttempt()
    {
        var config = CreateDefaultConfig();
        config.MaxRetries = 2;
        config.RateLimitIntervalMs = 50;
        var time = new TimerObservingFakeTimeProvider();
        var attemptTimes = new List<DateTimeOffset>();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                attemptTimes.Add(time.GetUtcNow());
                if (attemptTimes.Count <= 2)
                {
                    var retry = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    retry.Headers.RetryAfter =
                        new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(20));
                    return retry;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<anime><episode><epno type=\"1\">1</epno><title>Retry success</title></episode></anime>")
                };
            });
        var provider = new AniDbProvider(
            CreateHttpClient(handler.Object, config, time),
            MetadataCacheTestFactory.Create(),
            config,
            NullLogger<AniDbProvider>.Instance,
            timeProvider: time);

        var operation = provider.GetAnimeEpisodesAsync(1);
        await time.AdvanceToTimerAsync(TimeSpan.FromMilliseconds(20));
        await time.AdvanceToTimerAsync(TimeSpan.FromMilliseconds(30));
        await time.AdvanceToTimerAsync(TimeSpan.FromMilliseconds(20));
        await time.AdvanceToTimerAsync(TimeSpan.FromMilliseconds(30));
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(60));

        result.Should().ContainSingle();
        attemptTimes.Should().HaveCount(3);
        (attemptTimes[1] - attemptTimes[0]).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(50));
        (attemptTimes[2] - attemptTimes[1]).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(50));
    }

    private sealed class TimerObservingFakeTimeProvider : FakeTimeProvider
    {
        private readonly Channel<TimeSpan> _timerRegistrations = Channel.CreateUnbounded<TimeSpan>();

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _timerRegistrations.Writer.TryWrite(dueTime);
            return timer;
        }

        public async Task AdvanceToTimerAsync(TimeSpan expectedDueTime)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (true)
            {
                var dueTime = await _timerRegistrations.Reader.ReadAsync(timeout.Token);
                if (dueTime == expectedDueTime)
                {
                    Advance(expectedDueTime);
                    return;
                }
            }
        }
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_DtdDeclaration_ReturnsEmpty()
    {
        var (provider, _) = CreateProvider(content: """
            <!DOCTYPE anime [
              <!ENTITY exposed "expanded">
            ]>
            <anime><episode><epno type="1">1</epno><title>&exposed;</title></episode></anime>
            """);

        var result = await provider.GetAnimeEpisodesAsync(1);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_UnconfiguredClient_MakesZeroRequests()
    {
        var handler = new Mock<HttpMessageHandler>();
        var provider = new AniDbProvider(
            CreateHttpClient(handler.Object, new AniDbConfiguration
            {
                ClientName = string.Empty
            }),
            MetadataCacheTestFactory.Create(),
            new AniDbConfiguration { ClientName = string.Empty },
            NullLogger<AniDbProvider>.Instance);

        var result = await provider.GetAnimeEpisodesAsync(1);

        result.Should().BeEmpty();
        handler.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_CancellationBeforeRateLimit_MakesZeroRequests()
    {
        var (provider, handler) = CreateProvider();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await provider
            .Invoking(p => p.GetAnimeEpisodesAsync(1, cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        handler.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetAnimeEpisodesAsync_InternalTimeout_ReturnsEmptyWithoutCancelingCaller()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("simulated HttpClient deadline"));
        var provider = new AniDbProvider(
            CreateHttpClient(handler.Object, CreateDefaultConfig()),
            MetadataCacheTestFactory.Create(),
            CreateDefaultConfig(),
            NullLogger<AniDbProvider>.Instance);
        using var cts = new CancellationTokenSource();

        var result = await provider.GetAnimeEpisodesAsync(1, cts.Token);

        result.Should().BeEmpty();
        cts.IsCancellationRequested.Should().BeFalse();
    }

    private static MediaMatchHttpClient CreateHttpClient(
        HttpMessageHandler handler,
        AniDbConfiguration config,
        TimeProvider? timeProvider = null)
    {
        return new MediaMatchHttpClient(
            new HttpClient(handler),
            NullLogger<MediaMatchHttpClient>.Instance,
            config.MaxRetries,
            timeProvider,
            TimeSpan.FromSeconds(config.TimeoutSeconds),
            TimeSpan.FromSeconds(Math.Min(30, config.TimeoutSeconds)));
    }
}
