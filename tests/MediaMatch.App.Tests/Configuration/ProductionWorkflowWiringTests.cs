using FluentAssertions;
using System.Net;
using MediaMatch.Application;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MediaMatch.App.Tests.Configuration;

public sealed class ProductionWorkflowWiringTests
{
    [Fact]
    public async Task ProductionDi_ExplicitTmdbSelectionUsesOnlyConfiguredMovieProvider()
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
            });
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
        var unsupported = () => pipeline.ProcessBatchAsync(
            ["Selected.Movie.2020.mkv"],
            "tvmaze");
        await unsupported.Should().ThrowAsync<NotSupportedException>();
        var unconfigured = () => pipeline.ProcessBatchAsync(
            ["Selected.Show.S01E01.mkv"],
            "tvdb");
        await unconfigured.Should().ThrowAsync<InvalidOperationException>();
        requests.Should().ContainSingle();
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
            provider.GetRequiredService<SettingsViewModel>().Should().NotBeNull();
            provider.GetRequiredService<SfvPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<EpisodesPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<SubtitlePanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<FilterPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<ListPanelViewModel>().Should().NotBeNull();
            provider.GetRequiredService<MediaInfoInspectorViewModel>().Should().NotBeNull();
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
    public void ProductionWorkflowSettings_PresetEmptyPatternIsExplicit()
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
            .Should().BeEmpty();
        workflow.SelectRenamePattern(
                settings,
                "Series.S01E01.mkv")
            .Should().Be(settings.RenamePatterns.SeriesPattern);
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
