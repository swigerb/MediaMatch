using System.Text;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class SubtitlePanelViewModelTests
{
    [Fact]
    public void SourceContext_IdenticalBasenames_DisambiguatesVisibleAndAccessibleLabels()
    {
        var firstPath = Path.Combine(
            Path.GetTempPath(),
            "Library A",
            "Episode.mkv");
        var secondPath = Path.Combine(
            Path.GetTempPath(),
            "Library B",
            "Episode.mkv");
        var first = CreateResult(firstPath);
        var second = CreateResult(secondPath);

        first.SourceLabel.Should().Be($"Source: {firstPath}");
        second.SourceLabel.Should().Be($"Source: {secondPath}");
        first.SelectionAutomationName.Should().Contain(firstPath);
        second.SelectionAutomationName.Should().Contain(secondPath);
        first.SourceLabel.Should().NotBe(second.SourceLabel);
        first.SelectionAutomationName.Should().NotBe(second.SelectionAutomationName);
    }

    [Fact]
    public void ResultRow_OptionalLines_TakeNoSpaceUntilTheyHaveText()
    {
        var byName = new SubtitleResultViewModel { Title = "Episode", Language = "en" };
        var changes = new List<string?>();
        byName.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        byName.HasSourceLabel.Should().BeFalse("a name search has no source video");
        byName.HasOutputPath.Should().BeFalse();
        byName.HasStateLabel.Should().BeFalse();

        byName.OutputPath = "C:\\Videos\\Episode.srt";
        byName.DownloadState = SubtitleDownloadState.Success;

        byName.HasOutputPath.Should().BeTrue();
        byName.HasStateLabel.Should().BeTrue();
        changes.Should().Contain([
            nameof(SubtitleResultViewModel.HasOutputPath),
            nameof(SubtitleResultViewModel.HasStateLabel)]);
        CreateResult(Path.Combine(Path.GetTempPath(), "Episode.mkv"))
            .HasSourceLabel.Should().BeTrue();
    }

    [Fact]
    public async Task CancelSearch_MidSearch_KeepsFoundResultsAndStopsTheFileLoop()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_cancel_").FullName;
        try
        {
            var videos = new[] { "Show.S01E01.mkv", "Show.S01E02.mkv", "Show.S01E03.mkv" }
                .Select(name => Path.Combine(root, name))
                .ToArray();
            foreach (var video in videos)
                await File.WriteAllTextAsync(video, video);
            var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchAsync(
                    "Show.S01E01", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([new SubtitleDescriptor("First", "en", SubtitleFormat.SubRip, "OpenSubtitles", "1")]);
            provider.Setup(service => service.SearchAsync(
                    "Show.S01E02", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (string _, string _, CancellationToken token) =>
                {
                    secondStarted.TrySetResult();
                    using var registration = token.Register(() => secondCancelled.TrySetResult());
                    await Task.Delay(Timeout.Infinite, token);
                    return (IReadOnlyList<SubtitleDescriptor>)[];
                });
            var vm = CreateViewModel(provider.Object);
            vm.SetLoadedFilesProvider(() => videos);

            var search = vm.UseLoadedFilesCommand.ExecuteAsync(null);
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            vm.IsSearching.Should().BeTrue();
            vm.StatusMessage.Should().Be("Searching file 2 of 3... Select Cancel or press Esc to stop.");
            vm.CancelSearchCommand.Execute(null);

            vm.IsSearching.Should().BeFalse("the spinner stops as soon as the search is cancelled");
            vm.StatusMessage.Should().Be("Search cancelled. 1 result(s) kept.");
            await secondCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await search.WaitAsync(TimeSpan.FromSeconds(10));
            vm.Results.Select(result => result.Title).Should().Equal("First");
            vm.CanDownload.Should().BeFalse();
            vm.Results[0].IsSelected = true;
            vm.CanDownload.Should().BeTrue("results found before the cancel stay selectable");
            vm.StatusMessage.Should().Be("Search cancelled. 1 result(s) kept.");
            provider.Verify(service => service.SearchAsync(
                "Show.S01E03", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
                "the loop over the loaded files stops at the cancelled file");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CancelSearch_BeforeAnyResults_StopsAndTheNextSearchRuns()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider.Setup(service => service.SearchAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string query, string _, CancellationToken token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    started.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }

                return (IReadOnlyList<SubtitleDescriptor>)
                    [new SubtitleDescriptor(query, "en", SubtitleFormat.SubRip, "OpenSubtitles", query)];
            });
        var vm = CreateViewModel(provider.Object);
        vm.SearchQuery = "From";

        var first = vm.FindCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        vm.StatusMessage.Should().Be("Searching for \"From\"... Select Cancel or press Esc to stop.");
        vm.CancelSearchCommand.Execute(null);
        await first.WaitAsync(TimeSpan.FromSeconds(10));

        vm.IsSearching.Should().BeFalse();
        vm.Results.Should().BeEmpty();
        vm.StatusMessage.Should().Be("Search cancelled. 0 result(s) kept.");
        vm.FindCommand.CanExecute(null).Should().BeTrue();

        await vm.FindCommand.ExecuteAsync(null);

        vm.Results.Select(result => result.Title).Should().Equal("From");
        vm.StatusMessage.Should().Be("1 subtitle(s) found.");
    }

    [Fact]
    public async Task CancelSearch_ProviderIgnoresTheToken_DropsTheLateReply()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<IReadOnlyList<SubtitleDescriptor>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider.Setup(service => service.SearchAsync(
                "From", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                started.TrySetResult();
                return reply.Task;
            });
        var vm = CreateViewModel(provider.Object);
        vm.SearchQuery = "From";

        var search = vm.FindCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        vm.CancelSearchCommand.Execute(null);
        reply.SetResult([new SubtitleDescriptor("Late", "en", SubtitleFormat.SubRip, "OpenSubtitles", "late")]);
        await search.WaitAsync(TimeSpan.FromSeconds(10));

        vm.Results.Should().BeEmpty("a reply that arrives after the cancel adds nothing");
        vm.IsSearching.Should().BeFalse();
        vm.StatusMessage.Should().Be("Search cancelled. 0 result(s) kept.");
    }

    [Fact]
    public async Task CancelSearch_WhenIdleOrTwice_ChangesNothing()
    {
        var provider = CreateSearchAndDownloadProvider();
        var vm = CreateViewModel(provider.Object);
        vm.SearchQuery = "From";
        await vm.FindCommand.ExecuteAsync(null);

        vm.CancelSearchCommand.CanExecute(null).Should().BeTrue(
            "a focused Cancel must stay enabled while a search winds down");
        vm.CancelSearchCommand.Execute(null);
        vm.CancelSearchCommand.Execute(null);

        vm.IsSearching.Should().BeFalse();
        vm.Results.Should().ContainSingle();
        vm.StatusMessage.Should().Be("1 subtitle(s) found.");
    }

    [Fact]
    public async Task FindAsync_EnglishSelection_SendsProviderLanguageCode()
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(p => p.IsAvailable).Returns(true);
        provider.Setup(p => p.SearchAsync("Episode", "en", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var vm = new SubtitlePanelViewModel(
            provider.Object,
            NullLogger<SubtitlePanelViewModel>.Instance)
        {
            SearchQuery = "Episode",
            SelectedLanguageIndex = 1
        };

        await vm.FindCommand.ExecuteAsync(null);

        provider.Verify(
            p => p.SearchAsync("Episode", "en", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task FindAsync_AvailableProvider_ClearsStaleLoginWarning()
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(p => p.IsAvailable).Returns(true);
        provider.Setup(p => p.SearchAsync(
                "Episode",
                "en",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var vm = new SubtitlePanelViewModel(
            provider.Object,
            NullLogger<SubtitlePanelViewModel>.Instance)
        {
            SearchQuery = "Episode",
            SelectedLanguageIndex = 1,
            NeedsLogin = true
        };

        await vm.FindCommand.ExecuteAsync(null);

        vm.NeedsLogin.Should().BeFalse();
        vm.StatusMessage.Should().Contain("0 subtitle(s) found");
    }

    [Fact]
    public async Task FindAsync_AuthenticationFailure_OpensCriticalDiagnosticInsteadOfEmptyStatus()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider
            .Setup(service => service.SearchAsync(
                "Episode",
                "en",
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                diagnostics.RecordAuthenticationFailure(
                    "OpenSubtitles",
                    System.Net.HttpStatusCode.Unauthorized,
                    "opensubtitles_api_key");
                return Task.FromResult<IReadOnlyList<SubtitleDescriptor>>([]);
            });
        var vm = CreateViewModel(provider.Object, diagnostics);
        vm.SearchQuery = "Episode";
        vm.SelectedLanguageIndex = 1;

        await vm.FindCommand.ExecuteAsync(null);

        vm.Results.Should().BeEmpty();
        vm.HasSearchFailure.Should().BeTrue();
        vm.SearchFailureMessage.Should().Contain("HTTP 401");
        vm.SearchFailureRequiresConfiguration.Should().BeTrue();
        vm.StatusMessage.Should().NotContain("0 subtitle(s) found");
        vm.ShellStatusMessage.Should().BeEmpty(
            "the critical InfoBar is the single visible failure notification");
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests, "rate-limited")]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable, "HTTP 503")]
    [InlineData(null, "Check the connection")]
    public async Task FindAsync_RequestFailure_ReportsFailureWithoutProviderExceptionDetails(
        System.Net.HttpStatusCode? statusCode,
        string expectedMessage)
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider
            .Setup(service => service.SearchAsync(
                "Episode",
                "en",
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                diagnostics.RecordRequestFailure("OpenSubtitles", statusCode);
                return Task.FromResult<IReadOnlyList<SubtitleDescriptor>>([]);
            });
        var vm = CreateViewModel(provider.Object, diagnostics);
        vm.SearchQuery = "Episode";
        vm.SelectedLanguageIndex = 1;

        await vm.FindCommand.ExecuteAsync(null);

        vm.HasSearchFailure.Should().BeTrue();
        vm.SearchFailureMessage.Should().Contain(expectedMessage);
        vm.StatusMessage.Should().NotContain("0 subtitle(s) found");
        vm.SearchFailureMessage.Should().NotContain("secret");
    }

    [Fact]
    public async Task FindAsync_StaleFailure_DoesNotReplaceNewerEmptySuccess()
    {
        var oldResult =
            new TaskCompletionSource<IReadOnlyList<SubtitleDescriptor>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider.Setup(service => service.SearchAsync(
                "Old",
                "all",
                It.IsAny<CancellationToken>()))
            .Returns(oldResult.Task);
        provider.Setup(service => service.SearchAsync(
                "Current",
                "all",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var vm = CreateViewModel(provider.Object);
        vm.SearchQuery = "Old";
        var oldSearch = vm.FindCommand.ExecuteAsync(null);
        vm.SearchQuery = "Current";

        await vm.FindCommand.ExecuteAsync(null);
        oldResult.SetResult([]);
        await oldSearch;

        vm.HasSearchFailure.Should().BeFalse();
        vm.StatusMessage.Should().Be("0 subtitle(s) found.");
        vm.IsSearching.Should().BeFalse();
    }

    [Fact]
    public async Task FindAsync_StaleException_DoesNotReplaceNewerEmptySuccess()
    {
        var oldResult =
            new TaskCompletionSource<IReadOnlyList<SubtitleDescriptor>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider.Setup(service => service.SearchAsync(
                "Old",
                "all",
                It.IsAny<CancellationToken>()))
            .Returns(oldResult.Task);
        provider.Setup(service => service.SearchAsync(
                "Current",
                "all",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var vm = CreateViewModel(provider.Object);
        vm.SearchQuery = "Old";
        var oldSearch = vm.FindCommand.ExecuteAsync(null);
        vm.SearchQuery = "Current";

        await vm.FindCommand.ExecuteAsync(null);
        oldResult.SetException(new IOException("late failure"));
        await oldSearch;

        vm.HasSearchFailure.Should().BeFalse();
        vm.StatusMessage.Should().Be("0 subtitle(s) found.");
        vm.IsSearching.Should().BeFalse();
    }

    [Fact]
    public async Task FindAsync_ProviderUnavailable_ShowsSingleActionableNoticeState()
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(false);
        var vm = new SubtitlePanelViewModel(
            provider.Object,
            NullLogger<SubtitlePanelViewModel>.Instance)
        {
            SearchQuery = "Episode",
            StatusMessage = "Previous search status"
        };

        await vm.FindCommand.ExecuteAsync(null);

        vm.NeedsLogin.Should().BeTrue();
        vm.StatusMessage.Should().BeEmpty();
        vm.ShellStatusMessage.Should().BeEmpty(
            "the API-key InfoBar is the single visible configuration notice");
    }

    [Fact]
    public void RefreshProviderAvailability_KeySaved_RemovesTheMissingKeyNotice()
    {
        var hasKey = false;
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(() => hasKey);
        var vm = new SubtitlePanelViewModel(
            provider.Object,
            NullLogger<SubtitlePanelViewModel>.Instance);

        vm.RefreshProviderAvailability();
        vm.NeedsLogin.Should().BeTrue("the guidance must not wait for a failed search");

        hasKey = true;
        vm.RefreshProviderAvailability();
        vm.NeedsLogin.Should().BeFalse();
    }

    [Fact]
    public void OpenSettings_WhenRequested_NavigatesToSettings()
    {
        var navigation = new Mock<App.Services.INavigationService>();
        var vm = new SubtitlePanelViewModel(
            null,
            null,
            null,
            navigation.Object,
            NullLogger<SubtitlePanelViewModel>.Instance);

        vm.OpenSettingsCommand.Execute(null);

        navigation.Verify(service => service.NavigateTo("settings", "opensubtitles"), Times.Once);
    }

    [Fact]
    public async Task UseLoadedFiles_MultipleQueries_PreservesEachSourceAssociation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitles_").FullName;
        try
        {
            var first = Path.Combine(root, "Show.S01E01.mkv");
            var duplicate = Path.Combine(root, "Show.S01E02.mkv");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(duplicate, "duplicate");
            var shared = new SubtitleDescriptor(
                "Shared subtitle",
                "en",
                SubtitleFormat.SubRip,
                "OpenSubtitles",
                Hash: "same-hash");
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchAsync(
                    It.IsAny<string>(),
                    "en",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([shared]);
            var vm = new SubtitlePanelViewModel(
                provider.Object,
                NullLogger<SubtitlePanelViewModel>.Instance)
            {
                SelectedLanguageIndex = 1
            };
            vm.SetLoadedFilesProvider(() => [first, duplicate, first]);

            await vm.UseLoadedFilesCommand.ExecuteAsync(null);

            provider.Verify(service => service.SearchAsync(
                "Show.S01E01",
                "en",
                It.IsAny<CancellationToken>()), Times.Once);
            provider.Verify(service => service.SearchAsync(
                "Show.S01E02",
                "en",
                It.IsAny<CancellationToken>()), Times.Once);
            vm.Results.Should().HaveCount(2);
            vm.Results.Select(result => result.SourceVideoPath)
                .Should().Equal(first, duplicate);
            vm.StatusMessage.Should().Be("2 subtitle(s) found.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExactMatch_IsListedFirstAndMarked_UntilTheQueryIsEdited()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_exact_").FullName;
        try
        {
            var video = Path.Combine(root, "Movie.mkv");
            var content = new byte[200_003];
            new Random(1).NextBytes(content);
            await File.WriteAllBytesAsync(video, content);
            var byName = new SubtitleDescriptor("Release", "en", SubtitleFormat.SubRip, "OpenSubtitles", "1");
            var other = byName with { Name = "Other", DownloadUrl = "2" };
            var secondExact = byName with { Name = "Second", DownloadUrl = "3", IsExactMatch = true };
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchByHashAsync(
                    It.IsAny<string>(), content.Length, "all", It.IsAny<CancellationToken>()))
                .ReturnsAsync([byName with { IsExactMatch = true }, secondExact]);
            provider.Setup(service => service.SearchAsync(
                    It.IsAny<string>(), "all", It.IsAny<CancellationToken>()))
                .ReturnsAsync([other, byName]);
            var vm = CreateViewModel(provider.Object);

            await vm.LoadDroppedVideosAsync([video]);

            vm.Results.Select(result => (result.Title, result.IsExactMatch))
                .Should().Equal(("Release", true), ("Second", true), ("Other", false));
            vm.Results[0].SelectionAutomationName.Should().EndWith("Exact match for your video");
            vm.Results[2].SelectionAutomationName.Should().NotContain("Exact match");

            await vm.FindCommand.ExecuteAsync(null);
            vm.Results[0].IsExactMatch.Should().BeTrue();

            vm.SearchQuery = "Another title";
            await vm.FindCommand.ExecuteAsync(null);

            vm.Results.Should().HaveCount(2).And.OnlyContain(result => !result.IsExactMatch);
            provider.Verify(service => service.SearchByHashAsync(
                It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UseLoadedFilesCommand_IsAvailableOnlyWhileRenameHoldsASupportedVideo()
    {
        var vm = CreateViewModel(provider: null);
        IReadOnlyList<string> loaded = [];
        var changes = 0;
        vm.UseLoadedFilesCommand.CanExecuteChanged += (_, _) => changes++;

        vm.UseLoadedFilesCommand.CanExecute(null).Should().BeFalse("no Rename files are wired");
        vm.SetLoadedFilesProvider(() => loaded);
        vm.UseLoadedFilesCommand.CanExecute(null).Should().BeFalse("Rename is empty");

        loaded = [Path.Combine(Path.GetTempPath(), "notes.txt")];
        vm.NotifyLoadedFilesChanged();
        vm.UseLoadedFilesCommand.CanExecute(null).Should().BeFalse("Rename holds no video");

        loaded = [Path.Combine(Path.GetTempPath(), "Show.S01E01.mkv")];
        vm.NotifyLoadedFilesChanged();
        vm.UseLoadedFilesCommand.CanExecute(null).Should().BeTrue();
        changes.Should().Be(3, "wiring the provider and each Rename change refresh the button");
    }

    [Fact]
    public async Task UseSourceFolderCommand_IsAvailableOnlyAfterASourceVideoSearch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_source_").FullName;
        try
        {
            var video = Path.Combine(root, "Movie.mkv");
            await File.WriteAllTextAsync(video, "video");
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            var vm = CreateViewModel(provider.Object);
            var changes = 0;
            vm.UseSourceFolderCommand.CanExecuteChanged += (_, _) => changes++;

            vm.UseSourceFolderCommand.CanExecute(null).Should().BeFalse();

            await vm.LoadDroppedVideosAsync([video]);

            changes.Should().BeGreaterThan(0);
            vm.UseSourceFolderCommand.CanExecute(null).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LoadDroppedVideosAsync_ChangedSources_UpdateSameFolderDefault()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_drop_").FullName;
        var secondRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_drop_").FullName;
        try
        {
            var first = Path.Combine(root, "First.mkv");
            var second = Path.Combine(secondRoot, "Second.mp4");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchAsync(
                    It.IsAny<string>(),
                    "all",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            var vm = CreateViewModel(provider.Object);

            await vm.LoadDroppedVideosAsync([first]);
            vm.DestinationFolder.Should().Be(root);
            vm.DestinationDisplayText.Should()
                .Be("Same folder as source video");

            await vm.LoadDroppedVideosAsync([second]);
            vm.SourceVideoPath.Should().Be(second);
            vm.DestinationFolder.Should().Be(secondRoot);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LoadDroppedVideosAsync_CustomDestination_SurvivesSourceChanges()
    {
        var sourceRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_source_").FullName;
        var customRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_custom_").FullName;
        try
        {
            var video = Path.Combine(sourceRoot, "Episode.mkv");
            await File.WriteAllTextAsync(video, "video");
            var picker = new Mock<App.Services.IFolderPickerService>();
            picker.Setup(service => service.PickFolderAsync())
                .ReturnsAsync(customRoot);
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            var vm = new SubtitlePanelViewModel(
                provider.Object,
                Mock.Of<ISubtitleDownloadService>(),
                picker.Object,
                NullLogger<SubtitlePanelViewModel>.Instance);

            await vm.ChooseDestinationCommand.ExecuteAsync(null);
            await vm.LoadDroppedVideosAsync([video]);

            vm.DestinationFolder.Should().Be(customRoot);
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
            Directory.Delete(customRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LoadDroppedVideosAsync_UnsupportedDrop_PreservesValidSource()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_invalid_").FullName;
        try
        {
            var video = Path.Combine(root, "Episode.mkv");
            var text = Path.Combine(root, "notes.txt");
            await File.WriteAllTextAsync(video, "video");
            await File.WriteAllTextAsync(text, "text");
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            var vm = CreateViewModel(provider.Object);
            await vm.LoadDroppedVideosAsync([video]);

            await vm.LoadDroppedVideosAsync([text]);

            vm.SourceVideoPath.Should().Be(video);
            vm.DestinationFolder.Should().Be(root);
            vm.StatusMessage.Should().Contain("supported video file");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ChooseDestination_FolderPickerThrows_ReportsFailureAndPreservesDestination()
    {
        var picker = new Mock<App.Services.IFolderPickerService>();
        picker.Setup(service => service.PickFolderAsync())
            .ThrowsAsync(new IOException("picker unavailable"));
        var originalDestination = Path.Combine(Path.GetTempPath(), "original-destination");
        var vm = new SubtitlePanelViewModel(
            null,
            Mock.Of<ISubtitleDownloadService>(),
            picker.Object,
            NullLogger<SubtitlePanelViewModel>.Instance)
        {
            DestinationFolder = originalDestination
        };

        await vm.ChooseDestinationCommand.ExecuteAsync(null);

        vm.DestinationFolder.Should().Be(originalDestination);
        vm.StatusMessage.Should().Be(
            "Could not open the subtitle destination picker. Try again.");
        vm.StatusMessage.Should().NotContain("picker unavailable");
    }

    [Fact]
    public async Task DownloadSelected_WithExplicitDestination_UsesDownloadService()
    {
        var download = new Mock<ISubtitleDownloadService>();
        var destination = Path.Combine(Path.GetTempPath(), "mediamatch-subtitle-destination");
        download.Setup(service => service.DownloadAndSaveAsync(
                It.IsAny<SubtitleDescriptor>(),
                destination,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Path.Combine(destination, "Episode.en.srt"));
        var descriptor = new SubtitleDescriptor(
            "Episode",
            "en",
            SubtitleFormat.SubRip,
            "OpenSubtitles",
            "42",
            FileName: "Episode.srt");
        var vm = new SubtitlePanelViewModel(
            null,
            download.Object,
            Mock.Of<App.Services.IFolderPickerService>(),
            NullLogger<SubtitlePanelViewModel>.Instance)
        {
            DestinationFolder = destination
        };
        vm.Results.Add(new SubtitleResultViewModel
        {
            Title = descriptor.Name,
            Language = descriptor.Language,
            Descriptor = descriptor,
            IsSelected = true
        });

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        download.Verify(service => service.DownloadAndSaveAsync(
            descriptor,
            destination,
            It.IsAny<CancellationToken>()),
            Times.Once);
        vm.Results[0].DownloadState.Should().Be(SubtitleDownloadState.Success);
        vm.DownloadSummary.Should().Be(SubtitleDownloadSummary.Success);
    }

    [Fact]
    public async Task DownloadSelected_ReadOnlyDestination_ShowsRetryWithoutLeakingExceptionOrRequestingLogin()
    {
        var destination = Path.Combine(Path.GetTempPath(), "mediamatch-readonly");
        var descriptor = new SubtitleDescriptor("Episode", "en", SubtitleFormat.SubRip, "OpenSubtitles", "42");
        var download = new Mock<ISubtitleDownloadService>();
        download.Setup(service => service.DownloadAndSaveAsync(descriptor, destination, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException($"Write denied: {destination}"));
        var vm = new SubtitlePanelViewModel(null, download.Object, Mock.Of<App.Services.IFolderPickerService>(),
            NullLogger<SubtitlePanelViewModel>.Instance) { DestinationFolder = destination };
        var row = new SubtitleResultViewModel { Title = descriptor.Name, Language = descriptor.Language,
            Descriptor = descriptor, IsSelected = true };
        vm.Results.Add(row);

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        row.DownloadState.Should().Be(SubtitleDownloadState.Error);
        row.OutputPath.Should().Contain("Check the destination").And.NotContain(destination);
        vm.DownloadSummary.Should().Be(SubtitleDownloadSummary.Error);
        vm.SearchFailureMessage.Should().Contain("Downloaded 0 of 1").And.Contain("try again").And.NotContain(destination);
        vm.SearchFailureRequiresConfiguration.Should().BeFalse();
        vm.NeedsLogin.Should().BeFalse();
    }

    [Fact]
    public async Task DownloadSelected_DailyLimit_ExplainsQuotaInsteadOfHttpStatus()
    {
        var destination = Path.Combine(Path.GetTempPath(), "mediamatch-subtitle-quota");
        var descriptor = new SubtitleDescriptor("Episode", "en", SubtitleFormat.SubRip, "OpenSubtitles", "42");
        var diagnostics = new ProviderFailureDiagnostics();
        var download = new Mock<ISubtitleDownloadService>();
        download.Setup(service => service.DownloadAndSaveAsync(descriptor, destination, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                diagnostics.Record(new ProviderFailure(
                    "OpenSubtitles",
                    ProviderFailureKind.QuotaExceeded,
                    System.Net.HttpStatusCode.NotAcceptable));
                return Task.FromException<string>(new HttpRequestException(
                    "Response status code does not indicate success: 406 (Not Acceptable).",
                    null,
                    System.Net.HttpStatusCode.NotAcceptable));
            });
        var vm = new SubtitlePanelViewModel(
            null,
            download.Object,
            Mock.Of<App.Services.IFolderPickerService>(),
            Mock.Of<App.Services.INavigationService>(),
            NullLogger<SubtitlePanelViewModel>.Instance,
            diagnostics) { DestinationFolder = destination };
        vm.Results.Add(new SubtitleResultViewModel { Title = descriptor.Name, Language = descriptor.Language,
            Descriptor = descriptor, IsSelected = true });

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        vm.SearchFailureMessage.Should().Be(
            "OpenSubtitles daily download limit reached. Try again after it resets.");
        vm.SearchFailureRequiresConfiguration.Should().BeFalse();
        vm.DownloadSummary.Should().Be(SubtitleDownloadSummary.Error);
    }

    [Fact]
    public async Task DownloadSelected_ProviderReportsQuota_ShowsRemainingDownloads()
    {
        var destination = Path.Combine(Path.GetTempPath(), "mediamatch-subtitle-remaining");
        var descriptor = new SubtitleDescriptor("Episode", "en", SubtitleFormat.SubRip, "OpenSubtitles", "42");
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(p => p.Name).Returns("OpenSubtitles");
        provider.SetupGet(p => p.IsAvailable).Returns(true);
        provider.As<ISubtitleDownloadQuotaSource>().SetupGet(p => p.LastDownloadQuota)
            .Returns(new SubtitleDownloadQuota(99, null));
        var download = new Mock<ISubtitleDownloadService>();
        download.Setup(service => service.DownloadAndSaveAsync(descriptor, destination, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Path.Combine(destination, "Episode.en.srt"));
        var vm = new SubtitlePanelViewModel(
            provider.Object,
            download.Object,
            Mock.Of<App.Services.IFolderPickerService>(),
            NullLogger<SubtitlePanelViewModel>.Instance) { DestinationFolder = destination };
        vm.Results.Add(new SubtitleResultViewModel { Title = descriptor.Name, Language = descriptor.Language,
            Descriptor = descriptor, IsSelected = true });

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Be(
            $"Downloaded 1 subtitle(s) to {destination}. OpenSubtitles downloads remaining: 99.");
        vm.DownloadSummary.Should().Be(SubtitleDownloadSummary.Success);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubtitleSearch_MultipleDirectories_RoutesDroppedOrLoadedResultToItsSource(
        bool useLoadedFiles)
    {
        var firstRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_first_").FullName;
        var secondRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_second_").FullName;
        try
        {
            var firstVideo = Path.Combine(firstRoot, "One.mp4");
            var secondVideo = Path.Combine(secondRoot, "Two.mp4");
            await File.WriteAllTextAsync(firstVideo, "one");
            await File.WriteAllTextAsync(secondVideo, "two");
            var provider = CreateSearchAndDownloadProvider();
            var downloadService = new SubtitleDownloadService(
                [provider.Object],
                NullLogger<SubtitleDownloadService>.Instance);
            var vm = new SubtitlePanelViewModel(
                provider.Object,
                downloadService,
                Mock.Of<App.Services.IFolderPickerService>(),
                NullLogger<SubtitlePanelViewModel>.Instance);

            if (useLoadedFiles)
            {
                vm.SetLoadedFilesProvider(() => [firstVideo, secondVideo]);
                await vm.UseLoadedFilesCommand.ExecuteAsync(null);
            }
            else
            {
                await vm.LoadDroppedVideosAsync([firstVideo, secondVideo]);
            }

            vm.Results.Should().HaveCount(2);
            vm.DestinationDisplayText.Should()
                .Be("Same folder as source video");
            var secondResult = vm.Results.Single(
                result => result.SourceVideoPath == secondVideo);
            secondResult.IsSelected = true;

            await vm.DownloadSelectedCommand.ExecuteAsync(null);

            var savedPath = Path.Combine(secondRoot, "Two.en.srt");
            File.Exists(savedPath).Should().BeTrue();
            (await File.ReadAllTextAsync(savedPath)).Should().Contain("subtitle for Two");
            Directory.EnumerateFiles(firstRoot, "*.srt").Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LoadDroppedVideos_RepeatedBasenames_PreserveDistinctDirectories()
    {
        var firstRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_first_").FullName;
        var secondRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_second_").FullName;
        try
        {
            var firstVideo = Path.Combine(firstRoot, "Episode.mkv");
            var secondVideo = Path.Combine(secondRoot, "Episode.mkv");
            await File.WriteAllTextAsync(firstVideo, "one");
            await File.WriteAllTextAsync(secondVideo, "two");
            var descriptor = new SubtitleDescriptor(
                "Episode",
                "en",
                SubtitleFormat.SubRip,
                "OpenSubtitles",
                "episode-id",
                FileName: "Episode.srt");
            var provider = new Mock<ISubtitleProvider>();
            provider.SetupGet(service => service.Name).Returns("OpenSubtitles");
            provider.SetupGet(service => service.IsAvailable).Returns(true);
            provider.Setup(service => service.SearchAsync(
                    "Episode",
                    "all",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([descriptor]);
            provider.Setup(service => service.DownloadAsync(
                    descriptor,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream(
                    Encoding.UTF8.GetBytes("subtitle")));
            var vm = new SubtitlePanelViewModel(
                provider.Object,
                new SubtitleDownloadService(
                    [provider.Object],
                    NullLogger<SubtitleDownloadService>.Instance),
                Mock.Of<App.Services.IFolderPickerService>(),
                NullLogger<SubtitlePanelViewModel>.Instance);

            await vm.LoadDroppedVideosAsync([firstVideo, secondVideo]);
            foreach (var result in vm.Results)
                result.IsSelected = true;

            await vm.DownloadSelectedCommand.ExecuteAsync(null);

            vm.Results.Select(result => result.SourceVideoPath)
                .Should().Equal(firstVideo, secondVideo);
            File.Exists(Path.Combine(firstRoot, "Episode.en.srt")).Should().BeTrue();
            File.Exists(Path.Combine(secondRoot, "Episode.en.srt")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FindAsync_MultipleSourceFolders_RequiresExplicitCustomDestination()
    {
        var firstRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_first_").FullName;
        var secondRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_second_").FullName;
        try
        {
            var firstVideo = Path.Combine(firstRoot, "One.mp4");
            var secondVideo = Path.Combine(secondRoot, "Two.mp4");
            await File.WriteAllTextAsync(firstVideo, "one");
            await File.WriteAllTextAsync(secondVideo, "two");
            var provider = CreateSearchAndDownloadProvider();
            var vm = new SubtitlePanelViewModel(
                provider.Object,
                Mock.Of<ISubtitleDownloadService>(),
                Mock.Of<App.Services.IFolderPickerService>(),
                NullLogger<SubtitlePanelViewModel>.Instance);
            await vm.LoadDroppedVideosAsync([firstVideo, secondVideo]);
            vm.SearchQuery = "Unassociated";

            await vm.FindCommand.ExecuteAsync(null);
            vm.Results.Single().IsSelected = true;

            vm.Results.Single().SourceVideoPath.Should().BeEmpty();
            vm.DestinationDisplayText.Should().Be("Choose a custom folder");
            vm.CanDownload.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadSelected_CustomFolderChangeDuringDelayedSave_UsesFrozenDestinations()
    {
        var firstRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_first_").FullName;
        var secondRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_second_").FullName;
        var customRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_custom_").FullName;
        try
        {
            var firstVideo = Path.Combine(firstRoot, "One.mp4");
            var secondVideo = Path.Combine(secondRoot, "Two.mp4");
            await File.WriteAllTextAsync(firstVideo, "one");
            await File.WriteAllTextAsync(secondVideo, "two");
            var provider = CreateSearchAndDownloadProvider();
            var firstStarted =
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst =
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var destinations = new List<string>();
            var download = new Mock<ISubtitleDownloadService>();
            download.Setup(service => service.DownloadAndSaveAsync(
                    It.IsAny<SubtitleDescriptor>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (
                    SubtitleDescriptor subtitle,
                    string destination,
                    CancellationToken _) =>
                {
                    destinations.Add(destination);
                    if (destinations.Count == 1)
                    {
                        firstStarted.SetResult();
                        await releaseFirst.Task;
                    }

                    var path = Path.Combine(
                        destination,
                        subtitle.FileName ?? $"{subtitle.Name}.srt");
                    await File.WriteAllTextAsync(path, $"subtitle for {subtitle.Name}");
                    return path;
                });
            var picker = new Mock<App.Services.IFolderPickerService>();
            picker.Setup(service => service.PickFolderAsync()).ReturnsAsync(customRoot);
            var vm = new SubtitlePanelViewModel(
                provider.Object,
                download.Object,
                picker.Object,
                NullLogger<SubtitlePanelViewModel>.Instance);
            await vm.LoadDroppedVideosAsync([firstVideo, secondVideo]);
            foreach (var result in vm.Results)
                result.IsSelected = true;

            var downloadTask = vm.DownloadSelectedCommand.ExecuteAsync(null);
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await vm.ChooseDestinationCommand.ExecuteAsync(null);
            releaseFirst.SetResult();
            await downloadTask;

            destinations.Should().Equal(firstRoot, secondRoot);
            File.Exists(Path.Combine(firstRoot, "One.srt")).Should().BeTrue();
            File.Exists(Path.Combine(secondRoot, "Two.srt")).Should().BeTrue();
            Directory.EnumerateFiles(customRoot).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
            Directory.Delete(customRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FindAsync_NewSearch_ClearsCompletedDownloadSummary()
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider.Setup(service => service.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var vm = CreateViewModel(provider.Object);
        vm.SearchQuery = "Episode";
        vm.DownloadSummary = SubtitleDownloadSummary.Success;
        vm.StatusMessage = "Previous download completed.";

        await vm.FindCommand.ExecuteAsync(null);

        vm.DownloadSummary.Should().Be(SubtitleDownloadSummary.None);
        vm.StatusMessage.Should().Be("0 subtitle(s) found.");
    }

    [Fact]
    public async Task DownloadSelected_NewSourceDrop_CancelsSupersededBatch()
    {
        var firstRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_old_").FullName;
        var secondRoot = Directory.CreateTempSubdirectory("mediamatch_subtitle_new_").FullName;
        try
        {
            var oldVideo = Path.Combine(firstRoot, "Old.mp4");
            var newVideo = Path.Combine(secondRoot, "New.mp4");
            await File.WriteAllTextAsync(oldVideo, "old");
            await File.WriteAllTextAsync(newVideo, "new");
            var provider = CreateSearchAndDownloadProvider();
            var downloadStarted =
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var download = new Mock<ISubtitleDownloadService>();
            download.Setup(service => service.DownloadAndSaveAsync(
                    It.IsAny<SubtitleDescriptor>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (
                    SubtitleDescriptor subtitle,
                    string destination,
                    CancellationToken cancellationToken) =>
                {
                    downloadStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    var path = Path.Combine(destination, $"{subtitle.Name}.srt");
                    await File.WriteAllTextAsync(path, "late", cancellationToken);
                    return path;
                });
            var vm = new SubtitlePanelViewModel(
                provider.Object,
                download.Object,
                Mock.Of<App.Services.IFolderPickerService>(),
                NullLogger<SubtitlePanelViewModel>.Instance);
            await vm.LoadDroppedVideosAsync([oldVideo]);
            vm.Results.Single().IsSelected = true;

            var oldDownload = vm.DownloadSelectedCommand.ExecuteAsync(null);
            await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await vm.LoadDroppedVideosAsync([newVideo]);
            await oldDownload;

            vm.Results.Should().ContainSingle()
                .Which.SourceVideoPath.Should().Be(newVideo);
            vm.IsDownloading.Should().BeFalse();
            vm.IsSearching.Should().BeFalse();
            vm.DownloadSummary.Should().Be(SubtitleDownloadSummary.None);
            vm.HasSearchFailure.Should().BeFalse();
            Directory.EnumerateFiles(firstRoot, "*.srt").Should().BeEmpty();
            Directory.EnumerateFiles(secondRoot, "*.srt").Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(2, SubtitleDownloadSummary.Success)]
    [InlineData(1, SubtitleDownloadSummary.Warning)]
    [InlineData(0, SubtitleDownloadSummary.Error)]
    public async Task DownloadSelected_Completion_PublishesAnnouncementInputsBeforeOpeningSummary(
        int successCount,
        SubtitleDownloadSummary expectedSummary)
    {
        var download = new Mock<ISubtitleDownloadService>();
        var destination = Path.Combine(Path.GetTempPath(), "mediamatch-subtitle-destination");
        var descriptors = Enumerable.Range(0, 2)
            .Select(index => new SubtitleDescriptor(
                $"Episode {index}",
                "en",
                SubtitleFormat.SubRip,
                "OpenSubtitles",
                index.ToString()))
            .ToArray();
        for (var index = 0; index < descriptors.Length; index++)
        {
            var descriptor = descriptors[index];
            var setup = download.Setup(service => service.DownloadAndSaveAsync(
                descriptor,
                destination,
                It.IsAny<CancellationToken>()));
            if (index < successCount)
            {
                setup.ReturnsAsync(Path.Combine(destination, $"{index}.srt"));
            }
            else
            {
                setup.ThrowsAsync(new IOException("download failed"));
            }
        }

        var vm = new SubtitlePanelViewModel(
            null,
            download.Object,
            Mock.Of<App.Services.IFolderPickerService>(),
            NullLogger<SubtitlePanelViewModel>.Instance)
        {
            DestinationFolder = destination
        };
        foreach (var descriptor in descriptors)
        {
            vm.Results.Add(new SubtitleResultViewModel
            {
                Title = descriptor.Name,
                Language = descriptor.Language,
                Descriptor = descriptor,
                IsSelected = true
            });
        }

        var completionChanges = new List<(string Property, string Status,
            SubtitleDownloadSummary Summary, bool HasSummary)>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SubtitlePanelViewModel.StatusMessage) or
                nameof(SubtitlePanelViewModel.DownloadSummary) or
                nameof(SubtitlePanelViewModel.HasDownloadSummary))
            {
                completionChanges.Add((
                    args.PropertyName!,
                    vm.StatusMessage,
                    vm.DownloadSummary,
                    vm.HasDownloadSummary));
            }
        };

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        var finalChanges = completionChanges
            .Where(change => change.Summary == expectedSummary)
            .ToList();
        finalChanges.Select(change => change.Property).Should().Equal(
            nameof(SubtitlePanelViewModel.DownloadSummary),
            nameof(SubtitlePanelViewModel.HasDownloadSummary));

        if (successCount == descriptors.Length)
        {
            vm.StatusMessage.Should()
                .Be($"Downloaded {successCount} subtitle(s) to {destination}.");
            vm.HasSearchFailure.Should().BeFalse();
            vm.ShellStatusMessage.Should().Be(vm.StatusMessage);
        }
        else
        {
            vm.HasSearchFailure.Should().BeTrue();
            vm.SearchFailureMessage.Should().Contain(
                $"Downloaded {successCount} of {descriptors.Length} subtitle(s).");
            vm.StatusMessage.Should().BeEmpty();
            vm.ShellStatusMessage.Should().BeEmpty(
                "the error InfoBar is the single visible failure notification");
            vm.Results
                .Where(result => result.DownloadState == SubtitleDownloadState.Error)
                .Should().OnlyContain(result =>
                    result.OutputPath == "Download failed. Check the destination and try again.")
                .And.OnlyContain(result => !result.OutputPath.Contains("download failed"));
        }
    }

    private static SubtitlePanelViewModel CreateViewModel(
        ISubtitleProvider? provider,
        IProviderFailureDiagnostics? diagnostics = null) =>
        new(
            provider,
            Mock.Of<ISubtitleDownloadService>(),
            Mock.Of<App.Services.IFolderPickerService>(),
            Mock.Of<App.Services.INavigationService>(),
            NullLogger<SubtitlePanelViewModel>.Instance,
            diagnostics);

    private static SubtitleResultViewModel CreateResult(string sourceVideoPath) =>
        new()
        {
            Title = "Episode",
            Language = "English",
            SourceVideoPath = sourceVideoPath
        };

    private static Mock<ISubtitleProvider> CreateSearchAndDownloadProvider()
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(service => service.Name).Returns("OpenSubtitles");
        provider.SetupGet(service => service.IsAvailable).Returns(true);
        provider.Setup(service => service.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                string query,
                string language,
                CancellationToken cancellationToken) =>
            [
                new SubtitleDescriptor(
                    query,
                    "en",
                    SubtitleFormat.SubRip,
                    "OpenSubtitles",
                    query,
                    FileName: $"{query}.srt")
            ]);
        provider.Setup(service => service.DownloadAsync(
                It.IsAny<SubtitleDescriptor>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                SubtitleDescriptor subtitle,
                CancellationToken cancellationToken) => new MemoryStream(
                    Encoding.UTF8.GetBytes($"subtitle for {subtitle.Name}")));
        return provider;
    }
}
