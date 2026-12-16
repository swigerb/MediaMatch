using FluentAssertions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeViewModelB1RegressionTests
{
    [Fact]
    public async Task EpisodeHandoff_OmdbStringStableId_ReachesPreviewSelection()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_home_b1_handoff_").FullName;
        try
        {
            var source = Path.Combine(root, "Breaking.Bad.S01E01.mkv");
            await File.WriteAllTextAsync(source, "episode");
            MatchingOptions? captured = null;
            var preview = new Mock<IRenamePreviewService>();
            preview.As<IOptionsRenamePreviewService>()
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    root,
                    RenameAction.Move,
                    It.IsAny<MatchingOptions>(),
                    It.IsAny<CancellationToken>()))
                .Callback((
                    IReadOnlyList<string> _,
                    string _,
                    string _,
                    RenameAction _,
                    MatchingOptions options,
                    CancellationToken _) => captured = options)
                .ReturnsAsync(new FileOrganizationPlan(
                    Guid.NewGuid(),
                    root,
                    RenameAction.Move,
                    []));
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync())
                .ReturnsAsync(new AppSettings
                {
                    OutputFolders = new OutputFolderSettings
                    {
                        MoviesRoot = root,
                        SeriesRoot = root
                    }
                });
            var viewModel = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            viewModel.AddFiles([source]);
            var series = new SearchResult(
                "Breaking Bad",
                0,
                ExternalIds: ExternalIds.Create(
                    ExternalIdType.Imdb,
                    "tt0903747"),
                ProviderId: "tt0903747");
            var handoff = new EpisodesRenameHandoffEventArgs(
                [source],
                "OMDb",
                series,
                new SeriesInfo(
                    series.Name,
                    series.StableId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    ExternalIds: series.ExternalIds),
                [new Episode("Breaking Bad", 1, 1, "Pilot")]);

            await viewModel.PreviewEpisodesHandoffAsync(handoff);

            captured.Should().NotBeNull();
            captured!.Selection!.ProviderName.Should().Be("OMDb");
            captured.Selection.ProviderId.Should().Be("tt0903747");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
