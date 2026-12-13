using FluentAssertions;
using MediaMatch.Application;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.App.Tests.Configuration;

public sealed class ProductionWorkflowWiringTests
{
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
}
