using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeViewModelOmdbHandoffProductionTests
{
    [Fact]
    public async Task PreviewEpisodesHandoff_OmdbSeries_PassesStableIdAsSelectionProviderId()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_omdb_handoff_").FullName;
        try
        {
            var file = await CreateFileAsync(root, "The.Matrix.S01E01.mkv");
            var preview = new Mock<IRenamePreviewService>();
            var optionPreview = preview.As<IOptionsRenamePreviewService>();
            MatchingOptions? captured = null;
            optionPreview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    root,
                    RenameAction.Move,
                    It.IsAny<MatchingOptions>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((
                    IReadOnlyList<string> paths,
                    string _,
                    string outputRoot,
                    RenameAction action,
                    MatchingOptions options,
                    CancellationToken _) =>
                {
                    captured = options;
                    return new FileOrganizationPlan(
                        Guid.NewGuid(),
                        outputRoot,
                        action,
                        paths.Select(path => new FileOrganizationResult(
                            path,
                            Path.Combine(outputRoot, "result.mkv"),
                            1,
                            MediaType.TvSeries,
                            [],
                            true,
                            new MatchIdentity(
                                MediaType.TvSeries,
                                options.Selection!.Title!,
                                options.Selection.Year,
                                1,
                                1,
                                "Pilot",
                                options.Selection.ProviderName,
                                options.Selection.ProviderId,
                                Confidence: 1)))
                            .ToList());
                });
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = root,
                    SeriesRoot = root
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            vm.AddFiles([file]);
            var series = new SearchResult(
                "The Matrix",
                0,
                ExternalIds: ExternalIds.Create(ExternalIdType.Imdb, "tt0133093"),
                ProviderId: "tt0133093");
            var handoff = new EpisodesRenameHandoffEventArgs(
                [file],
                "OMDb",
                series,
                new SeriesInfo(
                    "The Matrix",
                    "tt0133093",
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    ExternalIds: series.ExternalIds),
                [new Episode("The Matrix", 1, 1, "Pilot")]);

            await vm.PreviewEpisodesHandoffAsync(handoff);

            captured.Should().NotBeNull();
            captured!.Selection!.ProviderName.Should().Be("OMDb");
            captured.Selection.ProviderId.Should().Be("tt0133093");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<string> CreateFileAsync(string root, string name)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllTextAsync(path, name);
        return path;
    }
}
