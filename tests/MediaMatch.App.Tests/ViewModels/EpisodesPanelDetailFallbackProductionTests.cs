using System.Reflection;
using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class EpisodesPanelDetailFallbackProductionTests
{
    [Fact]
    public async Task DetailFailureFallback_PreservesSelectedStableIdAndExternalIds()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(instance => instance.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("detail unavailable"));
        var externalIds = ExternalIds.Create(
            ExternalIdType.Imdb,
            "tt0903747");
        var selected = new SearchResult(
            "Severance",
            0,
            ExternalIds: externalIds,
            ProviderId: "tt0903747");
        var viewModel = new EpisodesPanelViewModel(
            [provider.Object],
            null,
            null,
            NullLogger<EpisodesPanelViewModel>.Instance);
        var method = typeof(EpisodesPanelViewModel).GetMethod(
            "GetSeriesInfoAsync",
            BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(IEpisodeProvider), typeof(SearchResult), typeof(CancellationToken)]);

        method.Should().NotBeNull();
        var task = (Task<SeriesInfo>)method!.Invoke(
            viewModel,
            [provider.Object, selected, CancellationToken.None])!;
        var fallback = await task;

        fallback.Id.Should().Be("tt0903747");
        fallback.ExternalIds.Should().BeSameAs(selected.ExternalIds);
    }
}
