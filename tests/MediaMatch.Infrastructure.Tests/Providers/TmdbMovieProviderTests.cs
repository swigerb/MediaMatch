using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Tests.Caching;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class TmdbMovieProviderTests
{
    private static readonly ApiConfiguration _defaultConfig = new()
    {
        TmdbApiKey = "test-key",
        TmdbBaseUrl = "https://api.tmdb.org/3",
        TmdbImageBaseUrl = "https://image.tmdb.org/t/p/original",
        Language = "en-US"
    };

    private static TmdbMovieProvider CreateProvider(
        HttpMessageHandler handler,
        MetadataCache? cache = null,
        ApiConfiguration? config = null)
    {
        var httpClient = new HttpClient(handler);
        var mmHttp = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        cache ??= MetadataCacheTestFactory.Create();
        return new TmdbMovieProvider(
            mmHttp,
            cache,
            config ?? _defaultConfig,
            NullLogger<TmdbMovieProvider>.Instance);
    }

    private static HttpMessageHandler CreateMockHandler(HttpStatusCode statusCode, string content)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
        return handler.Object;
    }

    private static Mock<HttpMessageHandler> CreateVerifiableMockHandler(HttpStatusCode statusCode, string content)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            })
            .Verifiable();
        return handler;
    }

    [Fact]
    public async Task SearchAsync_ValidQuery_ReturnsMovies()
    {
        const string json = """
            {"results":[{"id":550,"title":"Fight Club","original_title":"Fight Club","release_date":"1999-10-15","original_language":"en"}]}
            """;
        var provider = CreateProvider(CreateMockHandler(HttpStatusCode.OK, json));

        var results = await provider.SearchAsync("Fight Club");

        results.Should().ContainSingle();
        results[0].Name.Should().Be("Fight Club");
        results[0].Year.Should().Be(1999);
        results[0].TmdbId.Should().Be(550);
        results[0].Language.Should().Be("en");
    }

    [Fact]
    public async Task SearchAsync_WithYear_IncludesYearInUrl()
    {
        const string json = """{"results":[{"id":550,"title":"Fight Club","original_title":"Fight Club","release_date":"1999-10-15","original_language":"en"}]}""";
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                req.RequestUri!.ToString().Should().Contain("&year=1999");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            });

        var provider = CreateProvider(handler.Object);

        var results = await provider.SearchAsync("Fight Club", year: 1999);

        results.Should().ContainSingle();
    }

    [Fact]
    public async Task SearchAsync_NullResponse_ReturnsEmptyList()
    {
        var provider = CreateProvider(CreateMockHandler(HttpStatusCode.OK, "null"));

        var results = await provider.SearchAsync("nonexistent");

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_EmptyResults_ReturnsEmptyList()
    {
        var provider = CreateProvider(CreateMockHandler(HttpStatusCode.OK, """{"results":[]}"""));

        var results = await provider.SearchAsync("nonexistent");

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task GetMovieInfoAsync_ValidMovie_ReturnsMovieInfo()
    {
        const string json = """
            {
                "id":550,"title":"Fight Club","original_title":"Fight Club",
                "overview":"An insomniac...","tagline":"Mischief...",
                "release_date":"1999-10-15","poster_path":"/poster.jpg",
                "vote_average":8.4,"runtime":139,"imdb_id":"tt0137523",
                "original_language":"en","revenue":100853753,"budget":63000000,
                "genres":[{"name":"Drama"}],
                "credits":{
                    "cast":[{"id":819,"name":"Edward Norton","character":"The Narrator","profile_path":"/profile.jpg","order":0}],
                    "crew":[{"id":7467,"name":"David Fincher","department":"Directing","job":"Director","profile_path":null}]
                },
                "release_dates":{"results":[{"iso_3166_1":"US","release_dates":[{"certification":"R"}]}]},
                "belongs_to_collection":null
            }
            """;
        var provider = CreateProvider(CreateMockHandler(HttpStatusCode.OK, json));

        var movie = new Movie("Fight Club", 1999, TmdbId: 550);
        var info = await provider.GetMovieInfoAsync(movie);

        info.Name.Should().Be("Fight Club");
        info.Year.Should().Be(1999);
        info.TmdbId.Should().Be(550);
        info.ImdbId.Should().Be("tt0137523");
        info.Overview.Should().Be("An insomniac...");
        info.Tagline.Should().Be("Mischief...");
        info.PosterUrl.Should().Contain("/poster.jpg");
        info.Rating.Should().Be(8.4);
        info.Runtime.Should().Be(139);
        info.Certification.Should().Be("R");
        info.Genres.Should().ContainSingle().Which.Should().Be("Drama");
        info.Cast.Should().ContainSingle().Which.Name.Should().Be("Edward Norton");
        info.Crew.Should().ContainSingle().Which.Name.Should().Be("David Fincher");
        info.OriginalLanguage.Should().Be("en");
        info.Revenue.Should().Be(100853753);
        info.Budget.Should().Be(63000000);
    }

    [Fact]
    public async Task GetMovieInfoAsync_NullTmdbId_ThrowsArgumentException()
    {
        var provider = CreateProvider(CreateMockHandler(HttpStatusCode.OK, "{}"));
        var movie = new Movie("Unknown", 2020);

        var act = () => provider.GetMovieInfoAsync(movie);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetMovieInfoAsync_NullApiResponse_ThrowsInvalidOperationException()
    {
        var provider = CreateProvider(CreateMockHandler(HttpStatusCode.OK, "null"));
        var movie = new Movie("Fight Club", 1999, TmdbId: 550);

        var act = () => provider.GetMovieInfoAsync(movie);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task SearchAsync_UsesCaching_SecondCallSkipsHttp()
    {
        const string json = """{"results":[{"id":550,"title":"Fight Club","original_title":"Fight Club","release_date":"1999-10-15","original_language":"en"}]}""";
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, json);
        var cache = MetadataCacheTestFactory.Create();
        var provider = CreateProvider(handler.Object, cache);

        await provider.SearchAsync("Fight Club");
        await provider.SearchAsync("Fight Club");

        handler.Protected()
            .Verify("SendAsync", Times.Once(),
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SearchAsync_EmptyResult_RetriesProviderInsteadOfCachingFailure()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .SetupSequence<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"results":[]}""",
                    Encoding.UTF8,
                    "application/json")
            })
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"results":[{"id":550,"title":"Fight Club"}]}""",
                    Encoding.UTF8,
                    "application/json")
            });
        var provider = CreateProvider(handler.Object);

        (await provider.SearchAsync("Fight Club")).Should().BeEmpty();
        (await provider.SearchAsync("Fight Club")).Single().Name.Should().Be("Fight Club");

        handler.Protected().Verify(
            "SendAsync",
            Times.Exactly(2),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SearchAsync_SecondProviderInstance_ReusesPersistentCache()
    {
        const string json = """
            {"results":[{"id":550,"title":"Fight Club","original_title":"Fight Club","release_date":"1999-10-15","original_language":"en"}]}
            """;
        var root = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            nameof(TmdbMovieProviderTests),
            Guid.NewGuid().ToString("N"));
        try
        {
            using var firstMemory = new MemoryCache(new MemoryCacheOptions());
            var first = CreateProvider(
                CreateMockHandler(HttpStatusCode.OK, json),
                MetadataCacheTestFactory.Create(firstMemory, root));
            (await first.SearchAsync("Fight Club")).Should().ContainSingle();

            var offlineHandler = new Mock<HttpMessageHandler>();
            offlineHandler.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ThrowsAsync(new InvalidOperationException("Offline factory was called."));
            using var secondMemory = new MemoryCache(new MemoryCacheOptions());
            var second = CreateProvider(
                offlineHandler.Object,
                MetadataCacheTestFactory.Create(secondMemory, root));

            (await second.SearchAsync("Fight Club")).Single().Name.Should().Be("Fight Club");
            offlineHandler.Protected().Verify(
                "SendAsync",
                Times.Never(),
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>());
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SearchAsync_LiveConfiguredTtl_ExpiresPersistentEntry()
    {
        const string oldJson = """
            {"results":[{"id":550,"title":"Old Result"}]}
            """;
        const string freshJson = """
            {"results":[{"id":551,"title":"Fresh Result"}]}
            """;
        var root = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            nameof(TmdbMovieProviderTests),
            Guid.NewGuid().ToString("N"));
        var time = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var config = new ApiConfiguration
        {
            TmdbApiKey = "test-key",
            TmdbBaseUrl = "https://api.tmdb.org/3",
            CacheTtlMinutes = 1,
            Language = "en-US"
        };
        try
        {
            using var firstMemory = new MemoryCache(new MemoryCacheOptions());
            var first = CreateProvider(
                CreateMockHandler(HttpStatusCode.OK, oldJson),
                new MetadataCache(
                    firstMemory,
                    persistentCacheDirectory: root,
                    timeProvider: time),
                config);
            await first.SearchAsync("Fight Club");
            time.Advance(TimeSpan.FromMinutes(2));

            var freshHandler = CreateVerifiableMockHandler(HttpStatusCode.OK, freshJson);
            using var secondMemory = new MemoryCache(new MemoryCacheOptions());
            var second = CreateProvider(
                freshHandler.Object,
                new MetadataCache(
                    secondMemory,
                    persistentCacheDirectory: root,
                    timeProvider: time),
                config);
            var result = await second.SearchAsync("Fight Club");

            result.Single().Name.Should().Be("Fresh Result");
            freshHandler.Protected().Verify(
                "SendAsync",
                Times.Once(),
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>());
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SearchAsync_NoApiKey_ReturnsEmpty()
    {
        var config = new ApiConfiguration { TmdbApiKey = "" };
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, "{}");
        var httpClient = new HttpClient(handler.Object);
        var mmHttp = new MediaMatchHttpClient(httpClient, NullLogger<MediaMatchHttpClient>.Instance, maxRetries: 0);
        var provider = new TmdbMovieProvider(mmHttp, MetadataCacheTestFactory.Create(), config, NullLogger<TmdbMovieProvider>.Instance);

        var results = await provider.SearchAsync("Fight Club");

        results.Should().BeEmpty();
        handler.Protected().Verify("SendAsync", Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetMovieInfoAsync_NoApiKey_ReturnsMinimalInfo()
    {
        var config = new ApiConfiguration { TmdbApiKey = "" };
        var handler = CreateVerifiableMockHandler(HttpStatusCode.OK, "{}");
        var httpClient = new HttpClient(handler.Object);
        var mmHttp = new MediaMatchHttpClient(httpClient, NullLogger<MediaMatchHttpClient>.Instance, maxRetries: 0);
        var provider = new TmdbMovieProvider(mmHttp, MetadataCacheTestFactory.Create(), config, NullLogger<TmdbMovieProvider>.Instance);

        var movie = new Movie(Name: "Test", Year: 2024, TmdbId: 123);
        var info = await provider.GetMovieInfoAsync(movie);

        info.Name.Should().Be("Test");
        info.Year.Should().Be(2024);
        info.TmdbId.Should().BeNull();
        handler.Protected().Verify("SendAsync", Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public void IsConfigured_WithApiKey_ReturnsTrue()
    {
        var handler = CreateMockHandler(HttpStatusCode.OK, "{}");
        var provider = CreateProvider(handler);
        provider.IsConfigured.Should().BeTrue();
    }

    [Fact]
    public void IsConfigured_WithoutApiKey_ReturnsFalse()
    {
        var config = new ApiConfiguration { TmdbApiKey = "" };
        var handler = CreateMockHandler(HttpStatusCode.OK, "{}");
        var httpClient = new HttpClient(handler);
        var mmHttp = new MediaMatchHttpClient(httpClient, NullLogger<MediaMatchHttpClient>.Instance, maxRetries: 0);
        var provider = new TmdbMovieProvider(mmHttp, MetadataCacheTestFactory.Create(), config, NullLogger<TmdbMovieProvider>.Instance);
        provider.IsConfigured.Should().BeFalse();
    }
}
