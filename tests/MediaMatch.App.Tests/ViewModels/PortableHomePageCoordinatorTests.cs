using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Uno;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class PortableHomePageCoordinatorTests
{
    [Fact]
    public async Task PreviewAsync_MixedMedia_UsesEachPersistedPatternAndConfiguredRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "MediaMatch", Guid.NewGuid().ToString("N"));
        var movieRoot = Path.Combine(root, "Movies");
        var seriesRoot = Path.Combine(root, "Series");
        var musicRoot = Path.Combine(root, "Music");
        var movie = Path.Combine(root, "A.Movie.2026.mkv");
        var episode = Path.Combine(root, "A.Show.S01E02.mkv");
        var music = Path.Combine(root, "Track.flac");
        var settings = new AppSettings
        {
            RenamePatterns = new RenameSettings
            {
                MoviePattern = "movie-pattern",
                SeriesPattern = "series-pattern",
                AnimePattern = "anime-pattern"
            },
            MusicRenamePattern = "music-pattern",
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = movieRoot,
                SeriesRoot = seriesRoot,
                MusicRoot = musicRoot
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>();
        settingsRepository
            .Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var previewService = new Mock<IRenamePreviewService>();
        previewService
            .Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                RenameAction.Test,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                IReadOnlyList<string> paths,
                string pattern,
                string outputRoot,
                RenameAction action,
                CancellationToken _) =>
            {
                var path = paths.Single();
                var destination = Path.Combine(outputRoot, $"{pattern}{Path.GetExtension(path)}");
                return new FileOrganizationPlan(
                    Guid.NewGuid(),
                    outputRoot,
                    action,
                    [
                        new FileOrganizationResult(
                            path,
                            destination,
                            1f,
                            MediaDetectorFor(path),
                            [],
                            Success: true)
                    ]);
            });
        var coordinator = new PortableHomePageCoordinator(
            previewService.Object,
            settingsRepository.Object);

        var results = await coordinator.PreviewAsync([movie, episode, music]);

        results.Should().Equal(
            "movie-pattern.mkv",
            "series-pattern.mkv",
            "music-pattern.flac");
        VerifyPreview(previewService, movie, "movie-pattern", movieRoot);
        VerifyPreview(previewService, episode, "series-pattern", seriesRoot);
        VerifyPreview(previewService, music, "music-pattern", musicRoot);
        previewService.Verify(
            service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static MediaType MediaDetectorFor(string path) =>
        Path.GetExtension(path) switch
        {
            ".flac" => MediaType.Music,
            ".mkv" when Path.GetFileName(path).Contains("S01", StringComparison.Ordinal) =>
                MediaType.TvSeries,
            _ => MediaType.Movie
        };

    private static void VerifyPreview(
        Mock<IRenamePreviewService> previewService,
        string path,
        string pattern,
        string outputRoot) =>
        previewService.Verify(
            service => service.PreviewPlanAsync(
                It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { path })),
                pattern,
                Path.GetFullPath(outputRoot),
                RenameAction.Test,
                It.IsAny<CancellationToken>()),
            Times.Once);
}
