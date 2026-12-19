using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class EpisodesPanelB1RegressionTests
{
    [Fact]
    public async Task DetailFailureFallback_OmdbSeries_PreservesStableId()
    {
        var handoff = await CaptureDetailFailureHandoffAsync();
        handoff.SeriesInfo.Id.Should().Be("tt0903747");
    }

    [Fact]
    public async Task DetailFailureFallback_OmdbSeries_PreservesExternalIds()
    {
        var externalIds = ExternalIds.Create(
            ExternalIdType.Imdb,
            "tt0903747");
        var handoff = await CaptureDetailFailureHandoffAsync(externalIds);

        handoff.SeriesInfo.ExternalIds.Should().BeSameAs(externalIds);
        handoff.SeriesInfo.ExternalIds!.ImdbId.Should().Be("tt0903747");
    }

    private static async Task<EpisodesRenameHandoffEventArgs>
        CaptureDetailFailureHandoffAsync(ExternalIds? externalIds = null)
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_episodes_b1_fallback_").FullName;
        try
        {
            var loadedFile = Path.Combine(root, "Breaking.Bad.S01E01.mkv");
            await File.WriteAllTextAsync(loadedFile, "episode");
            var series = new SearchResult(
                "Breaking Bad",
                0,
                ExternalIds: externalIds,
                ProviderId: "tt0903747");
            var provider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
            provider.SetupGet(candidate => candidate.Name).Returns("OMDb");
            provider.As<IProviderIdentity>()
                .SetupGet(candidate => candidate.ProviderId)
                .Returns("omdb");
            provider.As<IConfiguredMetadataProvider>()
                .SetupGet(candidate => candidate.IsConfigured)
                .Returns(true);
            provider.Setup(candidate => candidate.SearchAsync(
                    "Breaking Bad",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([series]);
            provider.Setup(candidate => candidate.GetEpisodesAsync(
                    series,
                    SortOrder.Airdate,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new Episode("Breaking Bad", 1, 1, "Pilot")
                ]);
            provider.Setup(candidate => candidate.GetSeriesInfoAsync(
                    series,
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException(
                    "series detail unavailable"));
            var viewModel = new EpisodesPanelViewModel(
                [provider.Object],
                null,
                null,
                NullLogger<EpisodesPanelViewModel>.Instance);
            viewModel.SearchQuery = series.Name;
            viewModel.SetLoadedFilesProvider(() => [loadedFile]);
            EpisodesRenameHandoffEventArgs? handoff = null;
            viewModel.RenameHandoffRequested += (_, args) => handoff = args;

            await viewModel.FindCommand.ExecuteAsync(null);
            viewModel.EpisodeGroups[0].Episodes[0].IsSelected = true;
            viewModel.SendToRenameCommand.Execute(null);

            viewModel.StatusMessage.Should().NotContain("error");
            handoff.Should().NotBeNull();
            return handoff!;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
