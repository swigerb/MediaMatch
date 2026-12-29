using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class EpisodesPanelMissingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("missing-episodes").FullName;
    private readonly Mock<IMissingEpisodesService> _service = new();
    private readonly CopyingViewModel _viewModel;

    public EpisodesPanelMissingTests()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.As<IProviderIdentity>().SetupGet(item => item.ProviderId).Returns("tvmaze");
        provider.As<IConfiguredMetadataProvider>().SetupGet(item => item.IsConfigured).Returns(true);
        var picker = new Mock<IFolderPickerService>();
        picker.Setup(item => item.PickFolderAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_folder);
        _service.SetupGet(item => item.AvailableProviderIds).Returns(["tvmaze"]);
        _viewModel = new CopyingViewModel(provider.Object);
        _viewModel.ConfigureMissingEpisodes(
            _service.Object, new MediaFileDiscovery(new MediaPathFilter()), picker.Object);
        File.WriteAllText(Path.Combine(_folder, "Show.S01E01.mkv"), "video");
    }

    [Fact]
    public async Task FindMissing_Gaps_ShowsSeasonsAndCopiesThem()
    {
        MissingEpisodesRequest? request = null;
        Returns(value => request = value,
            new("Show", "1", MissingEpisodesStatus.HasGaps, 1,
            [
                new(1, false, [new("Show", 1, 2, "Second", AirDate: new(2020, 1, 8))]),
                new(2, true, [new("Show", 2, 1, "Third"), new("Show", 2, 2, "Fourth")])
            ], []),
            new("Down", null, MissingEpisodesStatus.ServiceUnavailable, 1, [], []));
        _viewModel.IncludeSpecials = true;

        await _viewModel.FindMissingCommand.ExecuteAsync(null);

        request!.Files.Should().ContainSingle();
        request.IncludeSpecials.Should().BeTrue();
        _viewModel.MissingItems.Select(item => item.Title).Should().Equal("Down", "Show · Season 1", "Show · Season 2");
        _viewModel.MissingItems[0].Detail.Should().StartWith("Not compared");
        _viewModel.MissingItems[1].Detail.Should().Be("S01E02 - Second - 2020-01-08");
        _viewModel.MissingItems[2].Detail.Should().Be("Whole season missing. Episodes: 2.");
        _viewModel.MissingSummary.Should().Be("Missing episodes: 3. Shows compared: 1 of 2.");
        _viewModel.HasMissingResults.Should().BeTrue();
        _viewModel.ShowEmptyState.Should().BeFalse();
        _viewModel.IsSearching.Should().BeFalse();
        _viewModel.SendToRenameCommand.CanExecute(null).Should().BeFalse();

        _viewModel.CopyEpisodeListCommand.CanExecute(null).Should().BeTrue();
        _viewModel.CopyEpisodeListCommand.Execute(null);
        _viewModel.Copied.Should().Contain("S01E02 - Second");
    }

    [Fact]
    public async Task FindMissing_ServiceIsDown_DoesNotClaimThatNothingIsMissing()
    {
        Returns(null, new MissingEpisodesShow("Down", null, MissingEpisodesStatus.ServiceUnavailable, 1, [], []));

        await _viewModel.FindMissingCommand.ExecuteAsync(null);

        _viewModel.MissingSummary.Should().Be("Missing episodes: 0. Shows compared: 0 of 1.");
        _viewModel.MissingItems.Should().ContainSingle();
    }

    [Fact]
    public async Task FindMissing_DvdOrderWithoutTheTvdb_ExplainsAndDoesNotSearch()
    {
        _viewModel.SelectedOrderIndex = (int)SortOrder.DvdOrder;

        await _viewModel.FindMissingCommand.ExecuteAsync(null);

        _viewModel.StatusMessage.Should().StartWith("Only TheTVDB");
        _viewModel.HasMissingResults.Should().BeFalse();
    }

    [Fact]
    public async Task Find_AfterMissingCheck_ReplacesTheResults()
    {
        Returns(null);
        await _viewModel.FindMissingCommand.ExecuteAsync(null);
        _viewModel.MissingSummary.Should().Be("No TV episodes found in this folder.");

        _viewModel.SearchQuery = "Show";
        await _viewModel.FindCommand.ExecuteAsync(null);

        _viewModel.HasMissingResults.Should().BeFalse();
    }

    [Fact]
    public void FindMissing_WithoutServices_IsDisabled() =>
        new EpisodesPanelViewModel().FindMissingCommand.CanExecute(null).Should().BeFalse();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Returns(Action<MissingEpisodesRequest>? capture, params MissingEpisodesShow[] shows) =>
        _service.Setup(item => item.FindAsync(
                It.IsAny<MissingEpisodesRequest>(),
                It.IsAny<IProgress<MissingEpisodesProgress>>(),
                It.IsAny<CancellationToken>()))
            .Callback((MissingEpisodesRequest request, IProgress<MissingEpisodesProgress>? _, CancellationToken _) =>
                capture?.Invoke(request))
            .ReturnsAsync(new MissingEpisodesReport("tvmaze", "TVmaze", SortOrder.Airdate, shows, 0));

    private sealed class CopyingViewModel(IEpisodeProvider provider)
        : EpisodesPanelViewModel(provider, null)
    {
        public string? Copied { get; private set; }

        internal override void CopyTextToClipboard(string text) => Copied = text;
    }
}
