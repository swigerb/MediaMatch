using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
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

public sealed class WikidataMovieProviderTests
{
    private const string WikidataUrl = "https://wikidata.test/w/api.php";

    [Theory]
    [InlineData("Q83495", true)]
    [InlineData("Q1", true)]
    [InlineData("q83495", false)]
    [InlineData("Q0", false)]
    [InlineData("Q083495", false)]
    [InlineData("tt0133093", false)]
    [InlineData("83495", false)]
    public void TryCreateMovieFromId_EnforcesCanonicalWikidataNamespace(
        string providerId,
        bool expected)
    {
        var requests = new List<Uri>();
        var provider = CreateFixtureProvider(requests);

        var accepted = provider.TryCreateMovieFromId("The Matrix", 1999, providerId, out var movie);

        accepted.Should().Be(expected);
        requests.Should().BeEmpty();
        if (accepted)
        {
            movie.ProviderId.Should().Be(providerId);
            movie.Name.Should().Be("The Matrix");
            movie.Year.Should().Be(1999);
            movie.TmdbId.Should().BeNull();
            movie.ImdbId.Should().BeNull();
        }
    }

    [Fact]
    public async Task SearchAsync_Matrix1999Fixture_ReturnsUniqueWikidataFilm()
    {
        var requests = new List<Uri>();
        var provider = CreateFixtureProvider(requests);

        var results = await provider.SearchAsync("The Matrix", 1999);

        var movie = results.Should().ContainSingle().Subject;
        movie.Name.Should().Be("The Matrix");
        movie.Year.Should().Be(1999);
        movie.ProviderId.Should().Be("Q83495");
        movie.ImdbId.Should().Be("tt0133093");
        movie.TmdbId.Should().BeNull();
        requests.Should().HaveCount(2);
        requests.Should().OnlyContain(request =>
            request.AbsolutePath.EndsWith("/w/api.php", StringComparison.Ordinal));
        requests.Should().Contain(request =>
            request.Query.Contains("action=wbsearchentities", StringComparison.Ordinal));
        requests.Should().Contain(request =>
            request.Query.Contains("action=wbgetentities", StringComparison.Ordinal));
        requests.Should().NotContain(request =>
            request.Query.Contains("sparql", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SearchAsync_SameTitleDifferentYear_RequiresYearAgreement()
    {
        var provider = CreateFixtureProvider();

        var results = await provider.SearchAsync("The Matrix", 2003);

        results.Should().ContainSingle()
            .Which.ProviderId.Should().Be("Q10003");
    }

    [Fact]
    public async Task SearchAsync_MissingYear_KeepsMultipleFilmCandidatesAmbiguous()
    {
        var provider = CreateFixtureProvider();

        var results = await provider.SearchAsync("The Matrix");

        results.Select(movie => movie.ProviderId).Should().BeEquivalentTo(
            "Q83495",
            "Q10003",
            "Q10005");
        results.Single(movie => movie.ProviderId == "Q10005").Year.Should().Be(0);
        results.Should().NotContain(movie =>
            movie.ProviderId == "Q10004" ||
            movie.ProviderId == "Q10006");
    }

    [Fact]
    public async Task SearchAsync_MissingYearWithFilenameYear_RejectsMissingReleaseClaim()
    {
        var provider = CreateFixtureProvider();

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().ContainSingle().Which.ProviderId.Should().Be("Q83495");
    }

    [Fact]
    public async Task SearchAsync_EntityAliasTitle_MatchesExactStructuredAlias()
    {
        var provider = CreateFixtureProvider();

        var results = await provider.SearchAsync("The Matrix (film)", 1999);

        results.Should().ContainSingle();
        results[0].Name.Should().Be("The Matrix (film)");
        results[0].ProviderId.Should().Be("Q83495");
    }

    [Fact]
    public async Task GetMovieInfoAsync_MapsActiveQualifiedAndMultilingualClaims()
    {
        var provider = CreateFixtureProvider();
        var movie = new Movie(
            "The Matrix",
            1999,
            ProviderId: "q83495");

        var info = await provider.GetMovieInfoAsync(movie);

        info.Name.Should().Be("The Matrix");
        info.Year.Should().Be(1999);
        info.ProviderId.Should().Be("Q83495");
        info.ImdbId.Should().Be("tt0133093");
        info.TmdbId.Should().BeNull();
        info.OriginalLanguage.Should().Be("en");
    }

    [Fact]
    public async Task SearchAsync_TitleOnlyInDeprecatedClaim_DoesNotMatch()
    {
        var provider = CreateContractProvider(
            """
            {
              "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
              "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1999-01-01T00:00:00Z", "precision": 11 } } } }],
              "P1476": [{ "rank": "deprecated", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "text": "Deprecated Title", "language": "en" } } } }]
            }
            """,
            entityLabel: "Unrelated label",
            searchLabel: "Unrelated result");

        var results = await provider.SearchAsync("Deprecated Title", 1999);

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_ReleaseYearOnlyInDeprecatedClaim_DoesNotMatch()
    {
        var provider = CreateContractProvider(
            """
            {
              "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
              "P577": [{ "rank": "deprecated", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1999-01-01T00:00:00Z", "precision": 11 } } } }],
              "P1476": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "text": "The Matrix", "language": "en" } } } }]
            }
            """);

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_FilmTypeOnlyInDeprecatedClaim_DoesNotMatch()
    {
        var provider = CreateContractProvider(
            """
            {
              "P31": [{ "rank": "deprecated", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
              "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1999-01-01T00:00:00Z", "precision": 11 } } } }],
              "P1476": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "text": "The Matrix", "language": "en" } } } }]
            }
            """);

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_ExternalIdsOnlyInDeprecatedClaims_DoNotMap()
    {
        var provider = CreateContractProvider(
            """
            {
              "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
              "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1999-01-01T00:00:00Z", "precision": 11 } } } }],
              "P1476": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "text": "The Matrix", "language": "en" } } } }],
              "P345": [{ "rank": "deprecated", "mainsnak": { "snaktype": "value", "datavalue": { "value": "tt0133093" } } }],
              "P4947": [{ "rank": "deprecated", "mainsnak": { "snaktype": "value", "datavalue": { "value": "603" } } }]
            }
            """);

        var movie = (await provider.SearchAsync("The Matrix", 1999))
            .Should().ContainSingle().Subject;

        movie.ImdbId.Should().BeNull();
        movie.TmdbId.Should().BeNull();
    }

    [Fact]
    public async Task SearchAsync_ReleaseDatePrecisionBelowYear_DoesNotMatch()
    {
        var provider = CreateContractProvider(
            """
            {
              "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
              "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1999-01-01T00:00:00Z", "precision": 8 } } } }],
              "P1476": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "text": "The Matrix", "language": "en" } } } }]
            }
            """);

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_PreferredAndNormalValues_PrefersPreferred()
    {
        var provider = CreateContractProvider(
            """
            {
              "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
              "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1999-01-01T00:00:00Z", "precision": 11 } } } }],
              "P1476": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "text": "The Matrix", "language": "en" } } } }],
              "P345": [
                { "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": "tt-normal" } } },
                { "rank": "preferred", "mainsnak": { "snaktype": "value", "datavalue": { "value": "tt-preferred" } } }
              ]
            }
            """);

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().ContainSingle().Which.ImdbId.Should().Be("tt-preferred");
    }

    [Fact]
    public async Task SearchAsync_UsesMetadataCacheForBothDocumentedRequests()
    {
        var requests = new List<Uri>();
        var provider = CreateFixtureProvider(requests);

        (await provider.SearchAsync("The Matrix", 1999)).Should().ContainSingle();
        (await provider.SearchAsync("The Matrix", 1999)).Should().ContainSingle();

        requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task SearchAsync_HttpFailure_ReturnsEmpty()
    {
        var handler = CreateHandler(
            (_, _) => Task.FromResult(new HttpResponseMessage(
                HttpStatusCode.InternalServerError)));
        var provider = CreateProvider(handler.Object, maxRetries: 0);

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_429RetryAfter_RetriesWithinBoundedBudgetAndUsesIdentifiedUserAgent()
    {
        var requests = new List<HttpRequestMessage>();
        var call = 0;
        var handler = CreateHandler((request, _) =>
        {
            requests.Add(request);
            if (++call == 1)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter =
                    new RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(limited);
            }

            return Task.FromResult(CreateResponse(request));
        });
        var provider = CreateProvider(handler.Object, maxRetries: 1);

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Should().ContainSingle();
        requests.Should().HaveCount(3);
        requests.Should().OnlyContain(request =>
            request.Headers.UserAgent.ToString()
                .Contains(
                    "https://github.com/swigerb/MediaMatch",
                    StringComparison.Ordinal));
    }

    [WikidataLiveFact]
    public async Task SearchAsync_LiveMatrix_DisambiguatesAndMapsExternalIds()
    {
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "MediaMatch/1.0 (https://github.com/swigerb/MediaMatch)");
        var http = new MediaMatchHttpClient(
            client,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 2,
            operationTimeout: TimeSpan.FromSeconds(30),
            maxRetryDelay: TimeSpan.FromSeconds(10));
        var provider = new WikidataMovieProvider(
            http,
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration(),
            NullLogger<WikidataMovieProvider>.Instance);

        var results = await provider.SearchAsync("The Matrix", 1999);
        var movie = results.Should().ContainSingle().Subject;
        movie.ProviderId.Should().Be("Q83495");
        movie.TmdbId.Should().Be(603);
        movie.ImdbId.Should().Be("tt0133093");
    }

    private static WikidataMovieProvider CreateFixtureProvider(
        List<Uri>? requests = null)
    {
        var handler = CreateHandler((request, _) =>
        {
            requests?.Add(request.RequestUri!);
            return Task.FromResult(CreateResponse(request));
        });
        return CreateProvider(handler.Object);
    }

    private static WikidataMovieProvider CreateContractProvider(
        string claimsJson,
        string entityLabel = "The Matrix",
        string searchLabel = "The Matrix")
    {
        using var claims = JsonDocument.Parse(claimsJson);
        var entityResponse = JsonSerializer.Serialize(new
        {
            entities = new Dictionary<string, object>
            {
                ["Q4242"] = new
                {
                    labels = new Dictionary<string, object>
                    {
                        ["en"] = new { language = "en", value = entityLabel }
                    },
                    claims = claims.RootElement
                }
            }
        });
        var searchResponse = JsonSerializer.Serialize(new
        {
            search = new[]
            {
                new { id = "Q4242", label = searchLabel, aliases = Array.Empty<string>() }
            }
        });
        var handler = CreateHandler((request, _) =>
            Task.FromResult(CreateResponse(
                request.RequestUri!.Query.Contains(
                    "action=wbsearchentities",
                    StringComparison.Ordinal)
                    ? searchResponse
                    : entityResponse)));
        return CreateProvider(handler.Object);
    }

    private static WikidataMovieProvider CreateProvider(
        HttpMessageHandler handler,
        int maxRetries = 0)
    {
        var httpClient = new HttpClient(handler);
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "MediaMatch/1.0 (https://github.com/swigerb/MediaMatch)");
        var http = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: maxRetries,
            operationTimeout: TimeSpan.FromSeconds(10),
            maxRetryDelay: TimeSpan.FromSeconds(1));
        return new WikidataMovieProvider(
            http,
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                WikidataBaseUrl = WikidataUrl,
                CacheTtlMinutes = 60
            },
            NullLogger<WikidataMovieProvider>.Instance);
    }

    private static Mock<HttpMessageHandler> CreateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(response);
        return handler;
    }

    private static HttpResponseMessage CreateResponse(HttpRequestMessage request)
    {
        var query = request.RequestUri!.Query;
        var fixture = query.Contains("action=wbsearchentities", StringComparison.Ordinal)
            ? "matrix-search.json"
            : query.Contains("action=wbgetentities", StringComparison.Ordinal)
                ? "matrix-entities.json"
                : throw new InvalidOperationException(
                    $"Unexpected Wikidata request: {request.RequestUri}");
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                ReadFixture(fixture),
                Encoding.UTF8,
                "application/json")
        };
    }

    private static HttpResponseMessage CreateResponse(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };

    public sealed class WikidataLiveFactAttribute : FactAttribute
    {
        public WikidataLiveFactAttribute()
        {
            if (!string.Equals(
                Environment.GetEnvironmentVariable("MEDIAMATCH_WIKIDATA_LIVE_TESTS"),
                "1",
                StringComparison.Ordinal))
            {
                Skip = "Set MEDIAMATCH_WIKIDATA_LIVE_TESTS=1 to run the Wikidata live test.";
            }
        }
    }

    private static string ReadFixture(string fileName) =>
        File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "Wikidata",
            fileName));
}
