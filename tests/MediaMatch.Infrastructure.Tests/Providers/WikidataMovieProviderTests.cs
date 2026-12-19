using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Tests.Caching;
using Microsoft.Extensions.Caching.Memory;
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

        results.Should().HaveCount(3);
        var movie = results[0];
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
    public async Task SearchAsync_SameTitleDifferentYear_OrdersExactYearFirst()
    {
        var provider = CreateFixtureProvider();

        var results = await provider.SearchAsync("The Matrix", 2003);

        results.Select(movie => movie.ProviderId).Should().ContainInOrder(
            "Q10003",
            "Q83495");
        results.Should().HaveCount(3);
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
    public async Task SearchAsync_FilenameYear_OrdersMissingReleaseClaimLast()
    {
        var provider = CreateFixtureProvider();

        var results = await provider.SearchAsync("The Matrix", 1999);

        results.Select(movie => movie.ProviderId).Should().ContainInOrder(
            "Q83495",
            "Q10005");
        results.Single(movie => movie.ProviderId == "Q10005").Year.Should().Be(0);
    }

    [Fact]
    public async Task SearchAsync_EntityAliasTitle_MatchesExactStructuredAlias()
    {
        var provider = CreateFixtureProvider();

        var results = await provider.SearchAsync("The Matrix (film)", 1999);

        results.Should().HaveCount(3);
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

        results.Should().ContainSingle()
            .Which.Year.Should().Be(0);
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

        results.Should().ContainSingle()
            .Which.Year.Should().Be(0);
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

        (await provider.SearchAsync("The Matrix", 1999)).Should().HaveCount(3);
        (await provider.SearchAsync("The Matrix", 1999)).Should().HaveCount(3);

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
    public async Task SearchAsync_429RetryAfter_UsesPerRequestUserAgentOverInjectedDefault()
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

        results.Should().HaveCount(3);
        results[0].ProviderId.Should().Be("Q83495");
        requests.Should().HaveCount(3);
        requests.Should().OnlyContain(request =>
            request.Headers.UserAgent.ToString()
                .Equals(
                    ProviderHttpClients.GetUserAgent(),
                    StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchAsync_DuneRemakes_OrdersRequestedYearFirstWithinTwoRequests()
    {
        var requests = new List<Uri>();
        var provider = CreateDuneProvider(requests);

        var newer = await provider.SearchAsync("Dune", 2021);
        requests.Should().HaveCount(2);
        newer.Select(movie => movie.ProviderId).Should().Equal(
            "Q116969229",
            "Q180735");

        var older = await provider.SearchAsync("Dune", 1984);
        requests.Should().HaveCount(4);
        older.Select(movie => movie.ProviderId).Should().Equal(
            "Q180735",
            "Q116969229");
    }

    [Fact]
    public async Task SearchAsync_RequestLanguage_UsesContextForSearchParameters()
    {
        var requests = new List<Uri>();
        var requestContext =
            new MediaMatch.Infrastructure.Configuration.MetadataRequestContext();
        var provider = CreateDuneProvider(requests, requestContext);
        using var scope = requestContext.BeginLanguage("de");

        await provider.SearchAsync("Dune", 2021);

        requests.Should().HaveCount(2);
        requests[0].Query.Should()
            .Contain("language=de")
            .And.Contain("uselang=de");
    }

    [Theory]
    [InlineData("Q11424", true)]
    [InlineData("Q24869", true)]
    [InlineData("Q202866", true)]
    [InlineData("Q29168811", true)]
    [InlineData("Q506240", true)]
    [InlineData("Q5398426", false)]
    [InlineData("Q21191270", false)]
    public async Task SearchAsync_FilmType_UsesCuratedFilmInstances(
        string instanceType,
        bool expected)
    {
        var provider = CreateContractProvider(
            $$"""
            {
              "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "{{instanceType}}" } } } }],
              "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+2021-01-01T00:00:00Z", "precision": 11 } } } }]
            }
            """);

        var results = await provider.SearchAsync("The Matrix", 2021);

        results.Any().Should().Be(expected);
    }

    [Fact]
    public async Task LookupByExternalIdAsync_WikidataImdbAndTmdb_ReturnsMappedCandidate()
    {
        var requests = new List<Uri>();
        var provider = CreateExternalIdProvider(requests);

        var qid = await provider.LookupByExternalIdAsync(
            ExternalIdType.Wikidata,
            "Q4242");
        var imdb = await provider.LookupByExternalIdAsync(
            ExternalIdType.Imdb,
            "tt1160419");
        var tmdb = await provider.LookupByExternalIdAsync(
            ExternalIdType.Tmdb,
            "438631");
        var cachedImdb = await provider.LookupByExternalIdAsync(
            ExternalIdType.Imdb,
            "tt1160419");

        foreach (var candidate in new[] { qid, imdb, tmdb, cachedImdb })
        {
            candidate.Should().NotBeNull();
            candidate!.ProviderId.Should().Be("Q4242");
            candidate.Title.Should().Be("Dune");
            candidate.PremiereYear.Should().Be(2021);
            candidate.Country.Should().Be("US");
            candidate.ExternalIds.WikidataId.Should().Be("Q4242");
            candidate.ExternalIds.ImdbId.Should().Be("tt1160419");
            candidate.ExternalIds.TmdbId.Should().Be("438631");
        }

        requests.Should().HaveCount(6);
        requests.Should().Contain(request =>
            Uri.UnescapeDataString(request.Query).Contains(
                "srsearch=haswbstatement:P345=tt1160419",
                StringComparison.Ordinal));
        requests.Should().Contain(request =>
            Uri.UnescapeDataString(request.Query).Contains(
                "srsearch=haswbstatement:P4947=438631",
                StringComparison.Ordinal));
        requests.Should().OnlyContain(request =>
            request.Query.Contains("sparql", StringComparison.OrdinalIgnoreCase) == false);
    }

    [Fact]
    public async Task SearchAsync_MultipleCountryIds_MapsIsoCodesInOneCachedBatch()
    {
        var requests = new List<Uri>();
        const string search = """
            {
              "search": [
                { "id": "Q4242", "label": "Example One", "aliases": [] },
                { "id": "Q4243", "label": "Example Two", "aliases": [] }
              ]
            }
            """;
        const string films = """
            {
              "entities": {
                "Q4242": {
                  "labels": { "en": { "language": "en", "value": "Example One" } },
                  "claims": {
                    "P31": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                    "P495": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q30" } } } }]
                  }
                },
                "Q4243": {
                  "labels": { "en": { "language": "en", "value": "Example Two" } },
                  "claims": {
                    "P31": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                    "P495": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q145" } } } }]
                  }
                }
              }
            }
            """;
        const string countries = """
            {
              "entities": {
                "Q30": { "claims": { "P297": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": "US" } } }] } },
                "Q145": { "claims": { "P297": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": "gb" } } }] } }
              }
            }
            """;
        var handler = CreateHandler((request, _) =>
        {
            requests.Add(request.RequestUri!);
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var payload = query.Contains("action=wbsearchentities", StringComparison.Ordinal)
                ? search
                : query.Contains("ids=Q145|Q30", StringComparison.Ordinal)
                    ? countries
                    : films;
            return Task.FromResult(CreateResponse(payload));
        });
        var provider = CreateProvider(handler.Object);

        var first = await provider.SearchAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie));
        var second = await provider.SearchAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie));

        first.Select(candidate => candidate.Country).Should().Equal("US", "GB");
        second.Select(candidate => candidate.Country).Should().Equal("US", "GB");
        var countryRequests = requests
            .Where(request =>
                Uri.UnescapeDataString(request.Query)
                    .Contains("ids=Q145|Q30", StringComparison.Ordinal))
            .ToList();
        countryRequests.Should().ContainSingle();
    }

    [Theory]
    [InlineData("USA")]
    [InlineData("")]
    public async Task SearchAsync_InvalidLengthP297_ReturnsCandidateWithoutCountry(string p297)
    {
        var search = """
            {
              "search": [{ "id": "Q4242", "label": "Dune", "aliases": [] }]
            }
            """;
        var films = """
            {
              "entities": {
                "Q4242": {
                  "labels": { "en": { "language": "en", "value": "Dune" } },
                  "claims": {
                    "P31": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                    "P495": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q30" } } } }]
                  }
                }
              }
            }
            """;
        var countries = JsonSerializer.Serialize(new
        {
            entities = new Dictionary<string, object>
            {
                ["Q30"] = new
                {
                    claims = new
                    {
                        P297 = new[]
                        {
                            new
                            {
                                mainsnak = new
                                {
                                    snaktype = "value",
                                    datavalue = new { value = p297 }
                                }
                            }
                        }
                    }
                }
            }
        });
        var handler = CreateHandler((request, _) =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var payload = query.Contains("action=wbsearchentities", StringComparison.Ordinal)
                ? search
                : query.Contains("ids=Q30", StringComparison.Ordinal)
                    ? countries
                    : films;
            return Task.FromResult(CreateResponse(payload));
        });
        var provider = CreateProvider(handler.Object);

        var result = await provider.SearchAsync(
            new MediaSearchQuery("Dune", MediaKinds.Movie));

        result.Should().ContainSingle()
            .Which.Country.Should().BeNull();
    }

    [Fact]
    public async Task SearchAsync_CountryMappingFailure_ReturnsCandidateWithoutCountry()
    {
        var handler = CreateHandler((request, _) =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            if (query.Contains("ids=Q30", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(
                    HttpStatusCode.InternalServerError));
            }

            var payload = query.Contains(
                "action=wbsearchentities",
                StringComparison.Ordinal)
                ? """
                  { "search": [{ "id": "Q4242", "label": "Dune", "aliases": [] }] }
                  """
                : """
                  {
                    "entities": {
                      "Q4242": {
                        "labels": { "en": { "language": "en", "value": "Dune" } },
                        "claims": {
                          "P31": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                          "P495": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q30" } } } }]
                        }
                      }
                    }
                  }
                  """;
            return Task.FromResult(CreateResponse(payload));
        });
        var provider = CreateProvider(handler.Object);

        var result = await provider.SearchAsync(
            new MediaSearchQuery("Dune", MediaKinds.Movie));

        result.Should().ContainSingle()
            .Which.Country.Should().BeNull();
    }

    [Fact]
    public async Task LookupByExternalIdAsync_PersistentCache_RoundTripsMappedCandidateAndCountry()
    {
        var cacheDirectory = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "WikidataMovieProviderTests",
            Guid.NewGuid().ToString("N"));
        try
        {
            using var firstMemory = new MemoryCache(new MemoryCacheOptions());
            var firstCache = new MetadataCache(
                firstMemory,
                persistentCacheDirectory: cacheDirectory);
            var firstRequests = new List<Uri>();
            var firstProvider = CreateExternalIdProvider(firstRequests, firstCache);

            var first = await firstProvider.LookupByExternalIdAsync(
                ExternalIdType.Wikidata,
                "Q4242");

            first.Should().NotBeNull();
            first!.Country.Should().Be("US");
            firstRequests.Should().HaveCount(2);

            using var secondMemory = new MemoryCache(new MemoryCacheOptions());
            var secondCache = new MetadataCache(
                secondMemory,
                persistentCacheDirectory: cacheDirectory);
            var secondRequests = 0;
            var secondHandler = CreateHandler((_, _) =>
            {
                secondRequests++;
                throw new InvalidOperationException(
                    "A persistent-cache hit must not issue an HTTP request.");
            });
            var secondProvider = CreateProvider(
                secondHandler.Object,
                cache: secondCache);

            var second = await secondProvider.LookupByExternalIdAsync(
                ExternalIdType.Wikidata,
                "Q4242");

            second.Should().BeEquivalentTo(first);
            secondRequests.Should().Be(0);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
                Directory.Delete(cacheDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task SearchAsync_Exhausted429Retry_ReturnsEmpty()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = CreateHandler((request, _) =>
        {
            requests.Add(request);
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter =
                new RetryConditionHeaderValue(TimeSpan.Zero);
            return Task.FromResult(limited);
        });
        var provider = CreateProvider(handler.Object, maxRetries: 1);

        var results = await provider.SearchAsync("Dune", 2021);

        results.Should().BeEmpty();
        requests.Should().HaveCount(2);
        requests.Should().OnlyContain(request =>
            request.Headers.UserAgent.ToString() ==
            ProviderHttpClients.GetUserAgent());
    }

    [Fact]
    public async Task SearchAsync_MalformedPayload_ReturnsEmpty()
    {
        var handler = CreateHandler((_, _) =>
            Task.FromResult(CreateResponse("{ malformed")));
        var provider = CreateProvider(handler.Object);

        var results = await provider.SearchAsync("Dune", 2021);

        results.Should().BeEmpty();
    }

    [WikidataLiveFact]
    public async Task SearchAsync_LiveMatrix_DisambiguatesAndMapsExternalIds()
    {
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            ProviderHttpClients.GetUserAgent());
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
        results.Select(candidate => candidate.ProviderId).Should().OnlyHaveUniqueItems();
        var movie = results.Should().ContainSingle(candidate =>
            candidate.Name == "The Matrix" && candidate.Year == 1999).Which;
        results[0].Should().Be(movie);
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

    private static WikidataMovieProvider CreateDuneProvider(
        List<Uri> requests,
        IMetadataRequestContext? requestContext = null)
    {
        const string search = """
            {
              "search": [
                { "id": "Q180735", "label": "Dune", "aliases": [] },
                { "id": "Q116969229", "label": "Dune", "aliases": [] }
              ]
            }
            """;
        const string entities = """
            {
              "entities": {
                "Q180735": {
                  "labels": { "en": { "language": "en", "value": "Dune" } },
                  "claims": {
                    "P31": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                    "P577": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1984-01-01T00:00:00Z", "precision": 11 } } } }]
                  }
                },
                "Q116969229": {
                  "labels": { "en": { "language": "en", "value": "Dune" } },
                  "claims": {
                    "P31": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                    "P577": [{ "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+2021-10-22T00:00:00Z", "precision": 11 } } } }]
                  }
                }
              }
            }
            """;
        var handler = CreateHandler((request, _) =>
        {
            requests.Add(request.RequestUri!);
            return Task.FromResult(CreateResponse(
                request.RequestUri!.Query.Contains(
                    "action=wbsearchentities",
                    StringComparison.Ordinal)
                    ? search
                    : entities));
        });
        return CreateProvider(
            handler.Object,
            requestContext: requestContext);
    }

    private static WikidataMovieProvider CreateExternalIdProvider(
        List<Uri> requests,
        MetadataCache? cache = null)
    {
        const string externalSearch = """
            {
              "query": {
                "search": [
                  { "ns": 0, "title": "Q9999", "snippet": "Decoy" },
                  { "ns": 0, "title": "Q4242", "snippet": "Dune" }
                ]
              }
            }
            """;
        const string entities = """
            {
              "entities": {
                "Q9999": {
                  "labels": { "en": { "language": "en", "value": "Dune Decoy" } },
                  "claims": {
                    "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                    "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+1984-01-01T00:00:00Z", "precision": 11 } } } }],
                    "P345": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": "tt9999999" } } }],
                    "P4947": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": "999999" } } }]
                  }
                },
                "Q4242": {
                  "labels": { "en": { "language": "en", "value": "Dune" } },
                  "aliases": {
                    "en": [{ "language": "en", "value": "Dune: Part One" }]
                  },
                  "claims": {
                    "P31": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q11424" } } } }],
                    "P577": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "time": "+2021-10-22T00:00:00Z", "precision": 11 } } } }],
                    "P345": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": "tt1160419" } } }],
                    "P4947": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": "438631" } } }],
                    "P495": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": { "id": "Q30" } } } }]
                  }
                }
              }
            }
            """;
        const string countries = """
            {
              "entities": {
                "Q30": {
                  "claims": {
                    "P297": [{ "rank": "normal", "mainsnak": { "snaktype": "value", "datavalue": { "value": "US" } } }]
                  }
                }
              }
            }
            """;
        var handler = CreateHandler((request, _) =>
        {
            requests.Add(request.RequestUri!);
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var content = query.Contains(
                "action=query",
                StringComparison.Ordinal)
                ? externalSearch
                : query.Contains("ids=Q30", StringComparison.Ordinal)
                    ? countries
                    : entities;
            return Task.FromResult(CreateResponse(content));
        });
        return CreateProvider(handler.Object, cache: cache);
    }

    private static WikidataMovieProvider CreateProvider(
        HttpMessageHandler handler,
        int maxRetries = 0,
        IMetadataRequestContext? requestContext = null,
        MetadataCache? cache = null)
    {
        var httpClient = new HttpClient(handler);
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "FixtureClient/9.9");
        var http = new MediaMatchHttpClient(
            httpClient,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: maxRetries,
            operationTimeout: TimeSpan.FromSeconds(10),
            maxRetryDelay: TimeSpan.FromSeconds(1));
        return new WikidataMovieProvider(
            http,
            cache ?? MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                WikidataBaseUrl = WikidataUrl,
                CacheTtlMinutes = 60
            },
            NullLogger<WikidataMovieProvider>.Instance,
            requestContext: requestContext);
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
