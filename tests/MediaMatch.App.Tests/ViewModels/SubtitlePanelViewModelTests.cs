using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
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
}
