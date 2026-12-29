using FluentAssertions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

/// <summary>
/// Smoke tests verifying all panel ViewModels can be constructed and expose
/// non-null commands. These catch binding-related NullReferenceExceptions
/// that would crash the app on launch.
/// </summary>
public sealed class PanelViewModelSmokeTests
{
    [Fact]
    public void FilterPanelViewModel_DefaultConstructor_CreatesNonNullCommands()
    {
        var vm = new FilterPanelViewModel();

        vm.ClearCommand.Should().NotBeNull();
        vm.LoadMediaInfoCommand.Should().NotBeNull();
        vm.Files.Should().NotBeNull();
        vm.MediaInfoEntries.Should().NotBeNull();
    }

    [Fact]
    public void FilterPanelViewModel_WithServices_CreatesNonNullCommands()
    {
        var analysis = new Mock<IMediaAnalysisService>();
        var logger = NullLogger<FilterPanelViewModel>.Instance;

        var vm = new FilterPanelViewModel(analysis.Object, logger);

        vm.ClearCommand.Should().NotBeNull();
        vm.Files.Should().NotBeNull();
    }

    [Fact]
    public void EpisodesPanelViewModel_DefaultConstructor_CreatesNonNullCommands()
    {
        var vm = new EpisodesPanelViewModel();

        vm.FindCommand.Should().NotBeNull();
        vm.Episodes.Should().NotBeNull();
    }

    [Fact]
    public void EpisodesPanelViewModel_WithServices_CreatesNonNullCommands()
    {
        var provider = new Mock<IEpisodeProvider>();
        var logger = NullLogger<EpisodesPanelViewModel>.Instance;

        var vm = new EpisodesPanelViewModel(provider.Object, logger);

        vm.FindCommand.Should().NotBeNull();
    }

    [Fact]
    public void SubtitlePanelViewModel_DefaultConstructor_CreatesNonNullCommands()
    {
        var vm = new SubtitlePanelViewModel();

        vm.FindCommand.Should().NotBeNull();
        vm.DownloadSelectedCommand.Should().NotBeNull();
        vm.Results.Should().NotBeNull();
    }

    [Fact]
    public void SubtitlePanelViewModel_WithServices_CreatesNonNullCommands()
    {
        var provider = new Mock<ISubtitleProvider>();
        var logger = NullLogger<SubtitlePanelViewModel>.Instance;

        var vm = new SubtitlePanelViewModel(provider.Object, logger);

        vm.FindCommand.Should().NotBeNull();
        vm.DownloadSelectedCommand.Should().NotBeNull();
    }

    [Fact]
    public void ListPanelViewModel_DefaultConstructor_CreatesNonNullCommands()
    {
        var vm = new ListPanelViewModel();

        vm.ApplyPatternCommand.Should().NotBeNull();
        vm.ClearCommand.Should().NotBeNull();
        vm.Files.Should().NotBeNull();
    }

    [Fact]
    public void ListPanelViewModel_WithServices_CreatesNonNullCommands()
    {
        var engine = new Mock<IExpressionEngine>();
        var logger = NullLogger<ListPanelViewModel>.Instance;

        var vm = new ListPanelViewModel(engine.Object, logger);

        vm.ApplyPatternCommand.Should().NotBeNull();
        vm.ClearCommand.Should().NotBeNull();
    }

    [Theory]
    [InlineData(typeof(FilterPanelViewModel))]
    [InlineData(typeof(EpisodesPanelViewModel))]
    [InlineData(typeof(SubtitlePanelViewModel))]
    [InlineData(typeof(ListPanelViewModel))]
    [InlineData(typeof(PresetEditorViewModel))]
    public void AllPanelViewModels_DefaultConstructor_DoesNotThrow(Type vmType)
    {
        var act = () => Activator.CreateInstance(vmType);

        act.Should().NotThrow($"{vmType.Name} must be constructable without parameters for XAML design-time use");
    }

    [Fact]
    public void PresetEditorViewModel_DefaultConstructor_CreatesNonNullOptionArrays()
    {
        var vm = new PresetEditorViewModel();

        vm.DatasourceOptions.Should().NotBeNull().And.NotBeEmpty();
        vm.LanguageOptions.Should().NotBeNull().And.NotBeEmpty();
        vm.EpisodeOrderOptions.Should().NotBeNull().And.NotBeEmpty();
        vm.MatchModeOptions.Should().NotBeNull().And.NotBeEmpty();
        vm.RenameActionOptions.Should().NotBeNull().And.NotBeEmpty();
    }

    [Fact]
    public void HomePanels_ProvideOwnedShellStatusContracts()
    {
        IHomePanelStatusProvider[] providers =
        [
            new HomeViewModel(),
            new EpisodesPanelViewModel(),
            new SubtitlePanelViewModel(),
            new SfvPanelViewModel(),
            new FilterPanelViewModel(),
            new ListPanelViewModel()
        ];

        providers.Should().OnlyContain(provider =>
            !string.IsNullOrWhiteSpace(provider.ShellStatusMessage) &&
            !string.IsNullOrWhiteSpace(provider.ShellStatusMetrics));
        providers.Should().OnlyContain(provider => !provider.ShellIsBusy);
    }

    [Fact]
    public void HomePanels_ReportTheirOwnStatusAndCounts()
    {
        var episodes = new EpisodesPanelViewModel { StatusMessage = "Episode search failed." };
        var subtitles = new SubtitlePanelViewModel { StatusMessage = "3 subtitle(s) found." };
        var sfv = new SfvPanelViewModel { StatusMessage = "Checksums calculated." };
        var filter = new FilterPanelViewModel { StatusMessage = "Filtered files ready." };
        var list = new ListPanelViewModel { StatusMessage = "Applied sequence." };

        episodes.ShellStatusMessage.Should().Be("Episode search failed.");
        subtitles.ShellStatusMessage.Should().Be("3 subtitle(s) found.");
        sfv.ShellStatusMessage.Should().Be("Checksums calculated.");
        filter.ShellStatusMessage.Should().Be("Filtered files ready.");
        list.ShellStatusMessage.Should().Be("Applied sequence.");

        episodes.ShellStatusMetrics.Should().Contain("candidate");
        subtitles.ShellStatusMetrics.Should().Contain("result");
        sfv.ShellStatusMetrics.Should().Contain("file").And.Contain("CRC32");
        filter.ShellStatusMetrics.Should().Contain("No files loaded").And.Contain("Archives");
        list.ShellStatusMetrics.Should().Contain("Sequence");
    }

    [Fact]
    public void HomePanels_ReportTheirOwnBusyState()
    {
        var rename = new HomeViewModel { IsProcessing = true };
        var episodes = new EpisodesPanelViewModel { IsSearching = true };
        var subtitles = new SubtitlePanelViewModel { IsDownloading = true };
        var sfv = new SfvPanelViewModel { IsVerifying = true };

        new IHomePanelStatusProvider[] { rename, episodes, subtitles, sfv }
            .Should().OnlyContain(provider => provider.ShellIsBusy);
    }

    [Fact]
    public async Task FilterPanelShellStatus_TracksPendingBackgroundAnalysis()
    {
        var pending = new TaskCompletionSource<MediaAnalysisResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var analysis = new Mock<IMediaAnalysisService>();
        analysis
            .Setup(service => service.AnalyzeAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(pending.Task);
        var path = Path.GetTempFileName();

        try
        {
            var vm = new FilterPanelViewModel(
                analysis.Object,
                NullLogger<FilterPanelViewModel>.Instance);
            vm.AddFiles([path]);

            vm.ShellIsBusy.Should().BeTrue();

            pending.SetResult(new MediaAnalysisResult(
                path,
                MediaType.Movie,
                1,
                "Sample",
                null,
                null,
                2026,
                null,
                null,
                null));
            for (var attempt = 0; attempt < 6_000 && vm.ShellIsBusy; attempt++)
                await Task.Delay(10);

            vm.ShellIsBusy.Should().BeFalse();
            vm.ShellStatusMetrics.Should().Contain("1 of 1");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
