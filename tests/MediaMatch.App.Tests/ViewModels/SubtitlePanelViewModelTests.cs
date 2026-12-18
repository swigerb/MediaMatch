using FluentAssertions;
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
        vm.ShellStatusMessage.Should().Be("Search for subtitles to begin.");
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
    public async Task UseLoadedFiles_MultipleQueries_DeduplicatesProviderResults()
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
            vm.Results.Should().ContainSingle();
            vm.StatusMessage.Should().Be("1 subtitle(s) found.");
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
                .Be($"Same folder as source video ({root})");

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

        var expectedStatus = successCount == descriptors.Length
            ? $"Downloaded {successCount} subtitle(s) to {destination}."
            : $"Downloaded {successCount} of {descriptors.Length} subtitle(s); {descriptors.Length - successCount} failed.";
        var finalChanges = completionChanges
            .Where(change =>
                change.Status == expectedStatus ||
                change.Summary == expectedSummary)
            .ToList();

        finalChanges.Select(change => change.Property).Should().Equal(
            nameof(SubtitlePanelViewModel.StatusMessage),
            nameof(SubtitlePanelViewModel.DownloadSummary),
            nameof(SubtitlePanelViewModel.HasDownloadSummary));
        finalChanges[0].Should().Be((
            nameof(SubtitlePanelViewModel.StatusMessage),
            expectedStatus,
            SubtitleDownloadSummary.None,
            false));
        finalChanges[1].Should().Be((
            nameof(SubtitlePanelViewModel.DownloadSummary),
            expectedStatus,
            expectedSummary,
            true));
        finalChanges[2].Should().Be((
            nameof(SubtitlePanelViewModel.HasDownloadSummary),
            expectedStatus,
            expectedSummary,
            true));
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
}
