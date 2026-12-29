using FluentAssertions;
using System.Reflection;
using System.Net;
using System.Text;
using System.Text.Json;
using MediaMatch.Application;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.App.Services;
using MediaMatch.App.Dialogs;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Commands;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MediaMatch.App.Tests.Configuration;

public sealed class ProductionWorkflowWiringTests
{
    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    public async Task EmbeddedConsole_PinnedEpisodeProviderWithoutKey_ReturnsConfigurationError(string command)
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_unconfigured_console_");
        try
        {
            var file = Path.Combine(directory.FullName, "Example.Show.S01E02.mkv");
            await File.WriteAllTextAsync(file, "fixture");
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(item => item.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppSettings());
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(new ApiConfiguration { MaxRetries = 0 },
                appSettings: new AppSettings(), persistentCacheDirectory: directory.FullName);
            services.AddSingleton(settings.Object);
            services.AddSingleton(Mock.Of<IFolderPickerService>());
            services.AddDesktopWorkflows();
            using var provider = services.BuildServiceProvider();
            var output = new Mock<IConsoleOutput>();
            var arguments = new List<string> { command, file, "--episode-api", "omdb", "--json" };
            if (command == "rename")
                arguments.Add("--dry-run");

            var exitCode = await provider.GetRequiredService<MediaMatchCommandLine>()
                .InvokeAsync([.. arguments], output.Object, Mock.Of<ICommandInteraction>(), directory.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            var result = output.Invocations.Select(call => call.Arguments[0])
                .OfType<CommandResultEvent>().Single().Result;
            result.EffectiveErrors.Should().Equal("Provider 'omdb' is not configured.");
            (await File.ReadAllTextAsync(file)).Should().Be("fixture");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProductionDi_ProviderConsumersUseStableRegistryIds()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_provider_identity_di_");
        try
        {
            var settingsRepository = new Mock<ISettingsRepository>();
            settingsRepository
                .Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AppSettings());
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration
                {
                    MaxRetries = 0
                },
                appSettings: new AppSettings
                {
                    ApiKeys = new ApiKeySettings
                    {
                        TmdbApiKey = "configured",
                        TvdbApiKey = "configured"
                    }
                },
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddSingleton(settingsRepository.Object);
            services.AddSingleton(Mock.Of<IFolderPickerService>());
            services.AddDesktopWorkflows();
            using var provider = services.BuildServiceProvider();

            provider.GetRequiredService<EpisodesPanelViewModel>()
                .DatasourceOptions.Should().Equal(
                    "TheMovieDB",
                    "TheTVDB",
                    "TVmaze");

            provider.GetRequiredService<AniDbTvdbMappingProvider>()
                .ResolveTvdbProvider()
                .Should().BeOfType<TvdbEpisodeProvider>();

            var request = new ConfigCheckRequest(
                new CommandOutputOptions(CommandOutputFormat.Json));
            var result = await provider.GetRequiredService<ICommandExecutor>()
                .ExecuteAsync(
                    request,
                    new CommandExecutionContext(
                        Guid.NewGuid(),
                        cacheDirectory.FullName,
                        request.Output,
                        Mock.Of<IConsoleOutput>(),
                        Mock.Of<ICommandInteraction>()));
            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            result.Items!.Value.EnumerateArray()
                .Select(item => item.GetProperty("name").GetString())
                .Should().Equal(
                    "tmdb",
                    "omdb",
                    "tvdb",
                    "tvmaze",
                    "wikidata",
                    "opensubtitles");
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public void DesktopProductionProviders_AllHaveHttpsAttributionMetadata()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_attribution_cache_");
        var profileDirectory =
            Directory.CreateTempSubdirectory("mediamatch_attribution_profile_");
        try
        {
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration { MaxRetries = 0 },
                appSettings: new AppSettings(),
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddMediaMatchLocalImdbIndex(profileDirectory.FullName);
            services.AddDesktopWorkflows();
            using var provider = services.BuildServiceProvider();

            var providers = provider.GetServices<IMediaMetadataProvider>().ToList();

            providers.Should().NotBeEmpty();
            foreach (var metadataProvider in providers)
            {
                metadataProvider.AttributionText.Should().NotBeNullOrWhiteSpace(
                    $"{metadataProvider.Id} must credit its metadata source");
                Uri.TryCreate(
                    metadataProvider.AttributionUrl,
                    UriKind.Absolute,
                    out var attributionUri).Should().BeTrue(
                    $"{metadataProvider.Id} must have an absolute attribution URL");
                attributionUri!.Scheme.Should().Be(Uri.UriSchemeHttps);
            }

            providers.Single(candidate =>
                candidate.Id.Equals("tvmaze", StringComparison.Ordinal))
                .DisplayName.Should().Be("TVmaze");
        }
        finally
        {
            profileDirectory.Delete(recursive: true);
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DesktopProductionCatalog_RegistryCatalogAndPipelineDatasources_MatchPerKind()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_catalog_di_");
        try
        {
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration { MaxRetries = 0 },
                appSettings: new AppSettings(),
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddMediaMatchLocalImdbIndex(cacheDirectory.FullName);
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(item => item.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppSettings());
            services.AddSingleton(settings.Object);
            services.AddSingleton(Mock.Of<IFolderPickerService>());
            services.AddDesktopWorkflows();
            using var provider = services.BuildServiceProvider();
            var registry = provider.GetRequiredService<IMediaProviderRegistry>();
            var pipeline = provider.GetRequiredService<IMatchingPipeline>()
                .Should().BeOfType<MatchingPipeline>().Subject;
            var catalog = provider.GetRequiredService<IDataSourceCatalog>();

            AssertCatalogMatches(registry, pipeline, catalog, MediaKinds.Movie);
            AssertCatalogMatches(registry, pipeline, catalog, MediaKinds.TvEpisode);
            AssertCatalogMatches(registry, pipeline, catalog, MediaKinds.Anime);

            var inventory = provider.GetRequiredService<IProviderCatalog>();
            inventory.Should().BeSameAs(registry);
            inventory.Capabilities.Where(item =>
                    item.SupportedKinds is MediaKinds.Music or MediaKinds.Subtitle)
                .Select(item => (item.Id, item.SupportedKinds, item.AuthMode, item.IsConfigured))
                .Should().BeEquivalentTo(new[]
                {
                    ("musicbrainz", MediaKinds.Music, ProviderAuthMode.Keyless, true),
                    ("acoustid", MediaKinds.Music, ProviderAuthMode.ApiKey, false),
                    ("opensubtitles", MediaKinds.Subtitle, ProviderAuthMode.ApiKey, false)
                });
            catalog.TryResolveMovie("opensubtitles", out _).Should().BeFalse();
            catalog.TryResolveEpisode("musicbrainz", out _).Should().BeFalse();
            var sharedCatalog = new MediaProviderCatalog(inventory);
            var home = new HomeViewModel(
                null,
                null,
                pipeline,
                null,
                providerRegistry: registry);
            var preset = new PresetEditorViewModel(
                provider.GetRequiredService<Core.Expressions.IExpressionEngine>(),
                registry);
            var expectedIds = sharedCatalog.Entries
                .Select(entry => entry.Id)
                .Order(StringComparer.OrdinalIgnoreCase);

            home.DatasourceProviderIds.Should().Equal(expectedIds);
            preset.DatasourceProviderIds.Should().Equal(expectedIds);
            catalog.Providers.Select(entry => entry.Id).Order(StringComparer.OrdinalIgnoreCase)
                .Should().Equal(expectedIds);
            home.DatasourceProviders
                .Select(entry => (entry.Id, entry.SupportedKinds, entry.IsConfigured))
                .OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
                .Should().Equal(preset.DatasourceProviders
                    .Select(entry => (entry.Id, entry.SupportedKinds, entry.IsConfigured))
                    .OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase));
            catalog.Providers
                .Select(entry => (entry.Id, entry.SupportedKinds, entry.IsConfigured))
                .OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
                .Should().Equal(sharedCatalog.Entries
                    .Select(entry => (entry.Id, entry.SupportedKinds, entry.IsConfigured))
                    .OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase));

            var output = new CommandOutputOptions(CommandOutputFormat.Json);
            var result = await provider.GetRequiredService<ICommandExecutor>().ExecuteAsync(
                new ProvidersListRequest(output),
                new CommandExecutionContext(Guid.NewGuid(), cacheDirectory.FullName, output,
                    Mock.Of<IConsoleOutput>(), Mock.Of<ICommandInteraction>()));
            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            var rows = result.Items!.Value.EnumerateArray()
                .ToDictionary(row => row.GetProperty("id").GetString()!, StringComparer.Ordinal);
            rows.Keys.Should().BeEquivalentTo(registry.Providers.Select(item => item.Id));
            var homeOptions = new[] {
                home.TvMazeDatasource, home.TmdbTvDatasource, home.TvDbDatasource, home.OmdbTvDatasource,
                home.ImdbLocalDatasource, home.WikidataDatasource, home.TmdbMovieDatasource, home.OmdbMovieDatasource,
                home.AniListDatasource, home.JikanDatasource
            };
            foreach (var option in homeOptions)
            {
                var row = rows[option.ProviderId];
                var kind = option.RequiredKind switch
                {
                    MediaKinds.Movie => "movie",
                    MediaKinds.TvEpisode => "tv",
                    MediaKinds.Anime => "anime",
                    _ => throw new InvalidOperationException($"Unexpected menu kind: {option.RequiredKind}.")
                };
                row.GetProperty("supportedKinds").EnumerateArray().Select(value => value.GetString())
                    .Should().Contain(kind, option.SelectionValue);
                option.IsConfigured.Should().Be(row.GetProperty("configured").GetBoolean(), option.SelectionValue);
                preset.LoadFromPreset(new PresetDefinitionSettings { Datasource = option.SelectionValue });
                preset.ToPreset().Datasource.Should().Be(option.SelectionValue, "editing a preset must preserve its media kind");
            }
            foreach (var entry in home.DatasourceProviders)
            {
                var row = rows[entry.Id];
                row.GetProperty("configured").GetBoolean().Should().Be(entry.IsConfigured, entry.Id);
                var kinds = row.GetProperty("supportedKinds").EnumerateArray()
                    .Select(value => value.GetString()).ToArray();
                kinds.Contains("movie").Should().Be(entry.SupportedKinds.HasFlag(MediaKinds.Movie), entry.Id);
                kinds.Contains("tv").Should().Be(entry.SupportedKinds.HasFlag(MediaKinds.TvEpisode), entry.Id);
                kinds.Contains("anime").Should().Be(entry.SupportedKinds.HasFlag(MediaKinds.Anime), entry.Id);
            }
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProductionDi_ExplicitTmdbSelectionUsesOnlyConfiguredMovieProvider()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_tmdb_di_");
        try
        {
            var requests = new List<Uri>();
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration
                {
                    MaxRetries = 0
                },
                appSettings: new AppSettings
                {
                    EnableOpportunisticMode = false,
                    ApiKeys = new ApiKeySettings
                    {
                        TmdbApiKey = "configured",
                        TvdbApiKey = string.Empty
                    }
                },
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddSingleton<IHttpClientFactory>(
                new RecordingHttpClientFactory(request =>
                {
                    requests.Add(request.RequestUri!);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """{"results":[]}""",
                            System.Text.Encoding.UTF8,
                            "application/json")
                    };
                }));
            services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
            using var provider = services.BuildServiceProvider();
            var pipeline = provider.GetRequiredService<IMatchingPipeline>();

            await pipeline.ProcessBatchAsync(
                ["Selected.Movie.2020.mkv"],
                "tmdb");

            requests.Should().ContainSingle()
                .Which.AbsolutePath.Should().Contain("/search/movie");
            var unconfigured = () => pipeline.ProcessBatchAsync(
                ["Selected.Show.S01E01.mkv"],
                "tvdb");
            await unconfigured.Should().ThrowAsync<InvalidOperationException>();
            requests.Should().ContainSingle();
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProductionDi_OmdbSuggestionAndExactReselectionPreserveStableImdbIdentity()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_omdb_identity_di_");
        try
        {
            var requests = new List<Uri>();
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration
                {
                    MaxRetries = 0,
                    OmdbBaseUrl = "https://omdb.test"
                },
                appSettings: new AppSettings
                {
                    EnableOpportunisticMode = false,
                    ApiKeys = new ApiKeySettings
                    {
                        OmdbApiKey = "configured"
                    }
                },
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddSingleton<IHttpClientFactory>(
                new RecordingHttpClientFactory(request =>
                {
                    requests.Add(request.RequestUri!);
                    request.RequestUri!.Host.Should().Be("omdb.test");
                    var query = request.RequestUri.Query;
                    var json = query.Contains("s=", StringComparison.Ordinal)
                        ? """
                          {
                            "Search": [{
                              "Title": "Breaking Bad",
                              "Year": "2008-2013",
                              "imdbID": "tt0903747"
                            }],
                            "Response": "True"
                          }
                          """
                        : query.Contains("Season=", StringComparison.Ordinal)
                            ? """
                              {
                                "Title": "Breaking Bad",
                                "Season": "1",
                                "Episodes": [{
                                  "Title": "Pilot",
                                  "Released": "2008-01-20",
                                  "Episode": "1",
                                  "imdbID": "tt0959621"
                                }],
                                "Response": "True"
                              }
                              """
                            : """
                              {
                                "Title": "Breaking Bad",
                                "imdbID": "tt0903747",
                                "Genre": "Crime, Drama",
                                "Plot": "A chemistry teacher turns to crime.",
                                "ImdbRating": "9.5",
                                "TotalSeasons": "1",
                                "Response": "True"
                              }
                              """;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            json,
                            Encoding.UTF8,
                            "application/json")
                    };
                }));
            services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
            using var serviceProvider = services.BuildServiceProvider();

            var omdb = serviceProvider
                .GetServices<IEpisodeProvider>()
                .OfType<OmdbMetadataProvider>()
                .Should()
                .ContainSingle()
                .Subject;
            serviceProvider.GetServices<IMediaMetadataProvider>()
                .Should()
                .Contain(provider => ReferenceEquals(provider, omdb));
            var productionPipeline = serviceProvider.GetRequiredService<IMatchingPipeline>()
                .Should().BeOfType<MatchingPipeline>().Subject;
            var exactPipeline = productionPipeline
                .Should().BeAssignableTo<IExactMatchingPipeline>().Subject;
            exactPipeline.GetExactIdProviderNames(MediaType.TvSeries)
                .Should().Contain("omdb");
            exactPipeline.GetExactIdProviderNames(MediaType.Movie)
                .Should().Contain("omdb");

            var releaseInfo = new ReleaseInfo(
                "Breaking.Bad.S01E01.mkv",
                "Breaking Bad",
                new SeasonEpisodeMatch(1, 1),
                null,
                VideoQuality.HD1080p,
                null,
                null,
                null,
                null,
                null);
            var matcher = new OpportunisticMatcher([omdb], []);
            var suggestions = await matcher.SuggestAsync(
                "Breaking.Bad.S01E01.mkv",
                new DetectionResult(
                    "Breaking.Bad.S01E01.mkv",
                    MediaType.TvSeries,
                    releaseInfo,
                    0.9f));

            suggestions.Should().ContainSingle();
            suggestions[0].ProviderName.Should().Be("OMDb");
            suggestions[0].ProviderKey.Should().Be("omdb");
            suggestions[0].ProviderId.Should().Be("tt0903747");

            var identity = new MatchIdentity(
                MediaType.TvSeries,
                suggestions[0].Title,
                suggestions[0].Year,
                1,
                1,
                "Pilot",
                suggestions[0].ProviderName,
                suggestions[0].ProviderId,
                ProviderKey: suggestions[0].ProviderKey);
            var result = await exactPipeline.ProcessAsync(
                "Breaking.Bad.S01E01.mkv",
                MatchSelection.FromIdentity(identity));

            result.IsMatch.Should().BeTrue();
            result.ProviderSource.Should().Be("OMDb");
            result.ProviderKey.Should().Be("omdb");
            result.Episode!.SeriesId.Should().Be("tt0903747");
            result.SeriesInfo!.ExternalIds!.ImdbId.Should().Be("tt0903747");
            MatchIdentity.From(result).ExternalIds!.ImdbId
                .Should().Be("tt0903747");
            result.Candidates.Should().ContainSingle()
                .Which.ProviderId.Should().Be("tt0903747");
            result.Candidates![0].ExternalIds!.ImdbId.Should().Be("tt0903747");
            requests.Should().NotBeEmpty();
            requests.Should().OnlyContain(request => request.Host == "omdb.test");
            requests.Should().NotContain(request =>
                request.Query.Contains("i=0", StringComparison.Ordinal));

            var preloadedSeries = new SearchResult(
                "Breaking Bad",
                0,
                ExternalIds: ExternalIds.Create(
                    ExternalIdType.Imdb,
                    "tt0903747"),
                ProviderId: "tt0903747");
            var preloadedResult = await productionPipeline.ProcessAsync(
                "Breaking.Bad.S01E01.mkv",
                new MatchingOptions(
                    mediaType: MediaType.TvSeries,
                    selection: MatchSelection.FromIdentity(identity),
                    episodeSeriesContext: new EpisodeSeriesContext(
                        "OMDb",
                        preloadedSeries,
                        result.SeriesInfo! with { ExternalIds = null },
                        [result.Episode!])));

            preloadedResult.IsMatch.Should().BeTrue();
            preloadedResult.ProviderKey.Should().Be("omdb");
            preloadedResult.Candidates.Should().ContainSingle()
                .Which.ProviderId.Should().Be("tt0903747");
            preloadedResult.Candidates[0]!.ExternalIds!.ImdbId
                .Should().Be("tt0903747");
            preloadedResult.SeriesInfo!.ExternalIds!.ImdbId
                .Should().Be("tt0903747");
            MatchIdentity.From(preloadedResult).ExternalIds!.ImdbId
                .Should().Be("tt0903747");

            var requestCount = requests.Count;
            await ((IEpisodeProvider)omdb)
                .GetEpisodesAsync(new SearchResult("Missing ID", 1));
            var missingInfo = await ((IEpisodeProvider)omdb)
                .GetSeriesInfoAsync(new SearchResult("Missing ID", 1));
            requests.Should().HaveCount(requestCount);
            missingInfo.Id.Should().BeEmpty();
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DialogWikidataSelection_WithRealProviderAndService_UsesOnlyCanonicalQidLookup()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_wikidata_dialog_");
        var requests = new List<Uri>();
        try
        {
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration
                {
                    MaxRetries = 0,
                    WikidataBaseUrl = "https://wikidata.test/w/api.php"
                },
                appSettings: new AppSettings(),
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddSingleton<IHttpClientFactory>(
                new RecordingHttpClientFactory(request =>
                {
                    requests.Add(request.RequestUri!);
                    var entityResponse = JsonSerializer.Serialize(new
                    {
                        entities = new Dictionary<string, object>
                        {
                            ["Q83495"] = new
                            {
                                labels = new Dictionary<string, object>
                                {
                                    ["en"] = new { language = "en", value = "The Matrix" }
                                },
                                claims = new Dictionary<string, object>
                                {
                                    ["P31"] = new[]
                                    {
                                        new
                                        {
                                            rank = "normal",
                                            mainsnak = new
                                            {
                                                snaktype = "value",
                                                datavalue = new
                                                {
                                                    value = new { id = "Q11424" }
                                                }
                                            }
                                        }
                                    },
                                    ["P577"] = new[]
                                    {
                                        new
                                        {
                                            rank = "normal",
                                            mainsnak = new
                                            {
                                                snaktype = "value",
                                                datavalue = new
                                                {
                                                    value = new
                                                    {
                                                        time = "+1999-01-01T00:00:00Z",
                                                        precision = 11
                                                    }
                                                }
                                            }
                                        }
                                    },
                                    ["P1476"] = new[]
                                    {
                                        new
                                        {
                                            rank = "normal",
                                            mainsnak = new
                                            {
                                                snaktype = "value",
                                                datavalue = new
                                                {
                                                    value = new
                                                    {
                                                        text = "The Matrix",
                                                        language = "en"
                                                    }
                                                }
                                            }
                                        }
                                    },
                                    ["P345"] = new[]
                                    {
                                        new
                                        {
                                            rank = "normal",
                                            mainsnak = new
                                            {
                                                snaktype = "value",
                                                datavalue = new { value = "tt0133093" }
                                            }
                                        }
                                    },
                                    ["P4947"] = new[]
                                    {
                                        new
                                        {
                                            rank = "normal",
                                            mainsnak = new
                                            {
                                                snaktype = "value",
                                                datavalue = new { value = "603" }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    });
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            entityResponse,
                            Encoding.UTF8,
                            "application/json")
                    };
                }));
            services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
            using var provider = services.BuildServiceProvider();

            var exactPipeline = provider.GetRequiredService<IMatchingPipeline>()
                .Should().BeAssignableTo<IExactMatchingPipeline>().Which;
            exactPipeline.GetExactIdProviderNames(MediaType.Movie)
                .Should().ContainSingle().Which.Should().Be("wikidata");
            exactPipeline.GetExactIdProviderNames(MediaType.TvSeries)
                .Should().NotContain("Wikidata");

            var wikidata = provider.GetServices<IMovieProvider>()
                .OfType<WikidataMovieProvider>()
                .Should().ContainSingle()
                .Which;
            ((IConfiguredMetadataProvider)wikidata).IsConfigured.Should().BeTrue();

            var viewModel = new MatchSelectionViewModel();
            viewModel.LoadSuggestions(
                "The.Matrix.1999.mkv",
                [],
                MediaType.Movie,
                new Dictionary<MediaType, IReadOnlyList<string>>
                {
                    [MediaType.Movie] = exactPipeline.GetExactIdProviderNames(MediaType.Movie)
                },
                providerIdOnly: true);
            viewModel.ProviderId = "q83495";

            viewModel.TryCreateSelection(out var rejected).Should().BeFalse();
            rejected.Should().BeNull();
            requests.Should().BeEmpty();

            viewModel.ProviderId = " Q83495 ";
            viewModel.TryCreateSelection(out var selection).Should().BeTrue();
            selection.Should().NotBeNull();
            selection!.ProviderName.Should().Be("wikidata");
            selection.ProviderId.Should().Be("Q83495");
            selection.MediaType.Should().Be(MediaType.Movie);

            var selectionService = new ProviderSelectionService(
                provider.GetServices<IMovieProvider>().ToArray(),
                []);
            var selected = await selectionService.SelectMovieAsync(
                "The Matrix",
                1999,
                selection);

            selected.Should().NotBeNull();
            selected!.ProviderName.Should().Be("Wikidata");
            selected.Movie.ProviderId.Should().Be("Q83495");
            selected.Movie.Name.Should().Be("The Matrix");
            selected.Movie.Year.Should().Be(1999);
            selected.Movie.ImdbId.Should().Be("tt0133093");
            selected.Movie.TmdbId.Should().Be(603);
            requests.Should().ContainSingle();
            requests[0].AbsolutePath.Should().Be("/w/api.php");
            requests[0].Query.Should().Contain("action=wbgetentities");
            requests[0].Query.Should().Contain("ids=Q83495");
            requests.Should().NotContain(request =>
                request.Query.Contains("wbsearchentities", StringComparison.Ordinal));
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProductionDi_AutoWithConfiguredTmdbDoesNotRequestTvMaze()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_tmdb_tvmaze_di_");
        try
        {
            var requests = new List<Uri>();
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration { MaxRetries = 0 },
                appSettings: new AppSettings
                {
                    EnableOpportunisticMode = false,
                    ApiKeys = new ApiKeySettings
                    {
                        TmdbApiKey = "configured"
                    }
                },
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddSingleton<IHttpClientFactory>(
                new RecordingHttpClientFactory(request =>
                {
                    requests.Add(request.RequestUri!);
                    var json = request.RequestUri!.AbsolutePath switch
                    {
                        "/3/search/tv" =>
                            """{"results":[{"id":1396,"name":"Breaking Bad"}]}""",
                        "/3/tv/1396" =>
                            """
                            {
                              "id":1396,
                              "name":"Breaking Bad",
                              "first_air_date":"2008-01-20",
                              "seasons":[{"season_number":1}]
                            }
                            """,
                        "/3/tv/1396/season/1" =>
                            """
                            {
                              "episodes":[{
                                "episode_number":1,
                                "name":"Pilot",
                                "air_date":"2008-01-20"
                              }]
                            }
                            """,
                        _ => throw new InvalidOperationException(
                            $"Unexpected request: {request.RequestUri}")
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            json,
                            System.Text.Encoding.UTF8,
                            "application/json")
                    };
                }));
            services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
            using var serviceProvider = services.BuildServiceProvider();

            var result = await serviceProvider
                .GetRequiredService<IMatchingPipeline>()
                .ProcessBatchAsync(
                    ["Breaking.Bad.S01E01.1080p.mkv"],
                    "auto");

            result.Should().ContainSingle();
            result[0].IsMatch.Should().BeTrue();
            result[0].ProviderSource.Should().Be("TMDB");
            requests.Should().NotBeEmpty();
            requests.Should().NotContain(
                request => request.Host.Equals(
                    "api.tvmaze.com",
                    StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tvmaze")]
    public async Task ProductionDi_AutomaticAndExplicitTvMazeMatchWithoutCredentials(
        string? datasource)
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_tvmaze_di_");
        try
        {
            var requests = new List<Uri>();
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration { MaxRetries = 0 },
                appSettings: new AppSettings
                {
                    EnableOpportunisticMode = false
                },
                persistentCacheDirectory: cacheDirectory.FullName);
            services.AddSingleton<IHttpClientFactory>(
                new RecordingHttpClientFactory(request =>
                {
                    requests.Add(request.RequestUri!);
                    var json = request.RequestUri!.AbsolutePath switch
                    {
                        "/search/shows" =>
                            """[{"score":1,"show":{"id":169,"name":"Breaking Bad"}}]""",
                        "/shows/169/episodes" =>
                            """[{"season":1,"number":1,"name":"Pilot","airdate":"2008-01-20"}]""",
                        "/shows/169" =>
                            """{"id":169,"name":"Breaking Bad","premiered":"2008-01-20","genres":["Drama"]}""",
                        _ => throw new InvalidOperationException(
                            $"Unexpected TVmaze request: {request.RequestUri}")
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            json,
                            System.Text.Encoding.UTF8,
                            "application/json")
                    };
                }));
            services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
            using var serviceProvider = services.BuildServiceProvider();

            var pipeline = serviceProvider.GetRequiredService<IMatchingPipeline>();
            var exactPipeline = pipeline.Should().BeAssignableTo<IExactMatchingPipeline>().Which;
            exactPipeline.GetExactIdProviderNames(MediaType.TvSeries).Should().Contain("tvmaze");
            exactPipeline.GetExactIdProviderNames(MediaType.Movie).Should().NotContain("tvmaze");
            exactPipeline.GetExactIdProviderNames(MediaType.Movie).Should().Contain("wikidata");

            var result = await pipeline.ProcessBatchAsync(
                ["Breaking.Bad.S01E01.1080p.mkv"],
                datasource ?? "auto");

            result.Should().ContainSingle();
            result[0].IsMatch.Should().BeTrue();
            result[0].ProviderSource.Should().Be("TVmaze");
            requests.Select(request => request.AbsolutePath).Should().Equal(
                "/search/shows",
                "/shows/169/episodes",
                "/shows/169");
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ProductionDi_FreshProfileRegistersConfiguredTvMazeProvider()
    {
        var cacheDirectory =
            Directory.CreateTempSubdirectory("mediamatch_tvmaze_fresh_profile_");
        try
        {
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                appSettings: new AppSettings(),
                persistentCacheDirectory: cacheDirectory.FullName);
            using var provider = services.BuildServiceProvider();

            var tvMaze = provider
                .GetServices<IEpisodeProvider>()
                .Single(candidate => candidate.Name == "TVmaze");

            ((IConfiguredMetadataProvider)tvMaze).IsConfigured.Should().BeTrue();
        }
        finally
        {
            cacheDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public void AddDesktopWorkflows_ExistingProfile_ResolvesHomeAndEveryModePanel()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_desktop_di_");
        try
        {
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings());
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(persistentCacheDirectory: directory.FullName);
            services.AddSingleton(settings.Object);
            services.AddSingleton(Mock.Of<IFolderPickerService>());
            services.AddDesktopWorkflows();
            services.AddSingleton<IUndoService>(Mock.Of<IUndoService>());
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true
            });

            provider.GetRequiredService<HomeViewModel>().HasFiles.Should().BeFalse();
            // Without it, the app silently ignores the choices to save files beside videos in Settings.
            typeof(HomeViewModel)
                .GetField("_postProcessPipeline", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(provider.GetRequiredService<HomeViewModel>())
                .Should().BeSameAs(provider.GetRequiredService<PostProcessPipeline>());
            provider.GetRequiredService<IMutationBoundary>().Should()
                .BeSameAs(provider.GetRequiredService<IMutationBoundary>());
            provider.GetRequiredService<ICommandExecutor>().Should()
                .BeOfType<ApplicationCommandExecutor>();
            provider.GetRequiredService<MediaMatchCommandLine>().Should().NotBeNull();
            provider.GetRequiredService<SettingsViewModel>().Should().NotBeNull();
            provider.GetRequiredService<WatchedFilesViewModel>().Should().NotBeNull();
            provider.GetRequiredService<SfvPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<EpisodesPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<SubtitlePanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<FilterPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<ListPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<MediaInfoInspectorViewModel>().Should().NotBeNull();
            provider.GetServices<IMovieProvider>()
                .OfType<WikidataMovieProvider>()
                .Should().ContainSingle()
                .Which.IsConfigured.Should().BeTrue();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void AddMediaMatchApplication_ResolvesGuiDiscoveryWithPresetSemantics()
    {
        var tempDir = Directory.CreateTempSubdirectory("mediamatch_gui_r3_");
        var root = Path.Combine(tempDir.FullName, "Samples", "Library");
        try
        {
            var includedDirectory = Directory.CreateDirectory(
                Path.Combine(root, "Show"));
            var excludedDirectory = Directory.CreateDirectory(
                Path.Combine(includedDirectory.FullName, "Samples"));
            var included = Path.Combine(includedDirectory.FullName, "included.mkv");
            File.WriteAllText(included, string.Empty);
            File.WriteAllText(Path.Combine(includedDirectory.FullName, "subtitle.srt"), string.Empty);
            File.WriteAllText(Path.Combine(excludedDirectory.FullName, "excluded.mkv"), string.Empty);
            var preset = new PresetDefinitionSettings
            {
                IncludeFilter = string.Empty,
                ExcludeDirectories = ["Samples"]
            };

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMediaMatchApplication();
            using var provider = services.BuildServiceProvider();
            var discovery = provider.GetRequiredService<MediaFileDiscovery>();
            var options = ProductionWorkflowSettings.CreateFilterOptions(
                root,
                preset,
                includeSubtitles: false,
                includeSidecars: false);

            discovery.Scan(root, recursive: true, options).Should().Equal(included);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ProductionWorkflowSettings_PresetEmptyPatternUsesMediaDefault()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMediaMatchApplication();
        using var provider = services.BuildServiceProvider();
        var workflow = provider.GetRequiredService<ProductionWorkflowSettings>();
        var settings = new AppSettings();
        var preset = new PresetDefinitionSettings { RenamePattern = string.Empty };

        workflow.SelectRenamePattern(
                settings,
                "Movie.2020.mkv",
                preset: preset)
                .Should().Be(settings.RenamePatterns.MoviePattern);
        workflow.SelectRenamePattern(
                settings,
                "Series.S01E01.mkv")
            .Should().Be(settings.RenamePatterns.SeriesPattern);
        workflow.SelectRenamePattern(
                settings,
                "Movie.2020.mkv",
                "explicit-{n}",
                preset)
                .Should().Be("explicit-{n}");
    }

    [Fact]
    public void ProductionWorkflowSettings_UsesPerMediaConfiguredDefaults()
    {
        var settings = new AppSettings
        {
            RenamePatterns = new RenameSettings
            {
                MoviePattern = "movie-{n}",
                SeriesPattern = "series-{n}",
                AnimePattern = "anime-{n}"
            },
            MusicRenamePattern = "music-{title}"
        };
        var workflow = new ProductionWorkflowSettings(new());

        workflow.SelectRenamePattern(settings, "Movie.2020.mkv")
            .Should().Be("movie-{n}");
        workflow.SelectRenamePattern(settings, "Series.S01E01.mkv")
            .Should().Be("series-{n}");
        workflow.SelectRenamePattern(settings, "Track.flac")
            .Should().Be("music-{title}");
    }

    [Fact]
    public async Task HomeViewModel_ScanUsesSelectedPresetFilter()
    {
        var tempDir = Directory.CreateTempSubdirectory("mediamatch_home_r3_");
        var root = Path.Combine(tempDir.FullName, "Samples", "Library");
        try
        {
            var show = Directory.CreateDirectory(Path.Combine(root, "Series"));
            var samples = Directory.CreateDirectory(Path.Combine(show.FullName, "Samples"));
            var video = Path.Combine(show.FullName, "Series.S01E01.mkv");
            var subtitle = Path.Combine(show.FullName, "Series.S01E01.srt");
            var sample = Path.Combine(samples.FullName, "Series.S01E01.sample.mkv");
            await File.WriteAllTextAsync(video, string.Empty);
            await File.WriteAllTextAsync(subtitle, string.Empty);
            await File.WriteAllTextAsync(sample, string.Empty);
            var viewModel = new HomeViewModel
            {
                SelectedPreset = new PresetDefinitionSettings
                {
                    IncludeFilter = "*.mkv",
                    ExcludeDirectories = ["Samples"]
                }
            };

            await viewModel.ScanDroppedFolderAsync(root);

            viewModel.OriginalFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(video);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    private static void AssertCatalogMatches(
        IMediaProviderRegistry registry,
        MatchingPipeline pipeline,
        IDataSourceCatalog catalog,
        MediaKinds kind)
    {
        var expected = new MediaProviderCatalog(registry)
            .GetProviders(kind)
            .Select(candidate => candidate.Id)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var pipelineIds = pipeline.GetDatasourceProviderIds(kind)
            .Order(StringComparer.OrdinalIgnoreCase);
        var catalogIds = kind switch
        {
            MediaKinds.Movie => catalog.MovieProviders,
            MediaKinds.TvEpisode => catalog.EpisodeProviders,
            MediaKinds.Anime => catalog.AnimeProviders,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        pipelineIds.Should().Equal(expected);
        catalogIds.Should().Equal(expected);
    }

    private sealed class RecordingHttpClientFactory(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new RecordingHandler(respond));

        private sealed class RecordingHandler(
            Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken) =>
                Task.FromResult(respond(request));
        }
    }
}
