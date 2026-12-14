using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FilterPanelViewModelTests
{
    [Fact]
    public void SelectedFileChanged_RefreshesLocalDetailsAndClearResetsThem()
    {
        var directory = CreateTempDirectory();
        try
        {
            var firstPath = Path.Combine(directory, "Show.S01E01.mp4");
            var secondPath = Path.Combine(directory, "Show.S01E02.mkv");
            File.WriteAllText(firstPath, "first");
            File.WriteAllText(secondPath, "second");

            var vm = new FilterPanelViewModel();
            vm.AddFiles([firstPath, secondPath]);

            vm.SelectedTabIndex = 0;
            vm.SelectedFile = vm.Files[0];

            vm.DetailMessage.Should().Contain("Unavailable");
            vm.DetailMessage.Should().NotContain("Select a file");
            vm.DetailEntries.Should().BeEmpty();

            vm.SelectedTabIndex = 1;
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "File" && entry.Value == "Show.S01E01.mp4");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Extension" && entry.Value == "mp4");

            vm.SelectedTabIndex = 3;
            vm.SelectedFile = vm.Files[1];

            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "File" && entry.Value == "Show.S01E02.mkv");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Path" && entry.Value == secondPath);
            vm.DetailEntries.Should().Contain(entry => entry.Key == "Size");

            vm.SelectedFile = null;
            vm.DetailEntries.Should().BeEmpty();
            vm.DetailMessage.Should().Be("Select a file to view details.");

            vm.SelectedFile = vm.Files[0];
            vm.ClearCommand.Execute(null);
            vm.Files.Should().BeEmpty();
            vm.DetailEntries.Should().BeEmpty();
            vm.SelectedFile.Should().BeNull();
            vm.DetailMessage.Should().Be("Select a file to view details.");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task SelectionChange_IgnoresLateAnalysisForPreviouslySelectedFile()
    {
        var directory = CreateTempDirectory();
        try
        {
            var firstPath = Path.Combine(directory, "Show.S01E01.mp4");
            var secondPath = Path.Combine(directory, "Show.S01E02.mkv");
            File.WriteAllText(firstPath, "first");
            File.WriteAllText(secondPath, "second");
            var firstResult = new TaskCompletionSource<MediaAnalysisResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var secondResult = new TaskCompletionSource<MediaAnalysisResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var analysis = new Mock<IMediaAnalysisService>();
            analysis.Setup(service =>
                    service.AnalyzeAsync(firstPath, It.IsAny<CancellationToken>()))
                .Returns(firstResult.Task);
            analysis.Setup(service =>
                    service.AnalyzeAsync(secondPath, It.IsAny<CancellationToken>()))
                .Returns(secondResult.Task);
            var vm = new FilterPanelViewModel(analysis.Object, null);
            vm.AddFiles([firstPath, secondPath]);
            vm.SelectedTabIndex = 1;

            vm.SelectedFile = vm.Files[0];
            vm.SelectedFile = vm.Files[1];
            secondResult.SetResult(CreateAnalysisResult(secondPath, MediaType.TvSeries));
            await WaitUntilAsync(() =>
                vm.MediaInfoEntries.Any(entry =>
                    entry.Key == "File" && entry.Value == "Show.S01E02.mkv"));

            firstResult.SetResult(CreateAnalysisResult(firstPath, MediaType.Movie));
            await Task.Delay(50);

            vm.MediaInfoEntries.Should().ContainSingle(entry => entry.Key == "File")
                .Which.Value.Should().Be("Show.S01E02.mkv");
            vm.DetailEntries.Should().ContainSingle(entry => entry.Key == "File")
                .Which.Value.Should().Be("Show.S01E02.mkv");
            vm.DetailEntries.Should().ContainSingle(entry => entry.Key == "Media type")
                .Which.Value.Should().Be("TvSeries");

            await vm.LoadMediaInfoCommand.ExecuteAsync(secondPath);
            vm.MediaInfoEntries.Should().ContainSingle(entry => entry.Key == "File")
                .Which.Value.Should().Be("Show.S01E02.mkv");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static MediaAnalysisResult CreateAnalysisResult(string filePath, MediaType mediaType) =>
        new(
            filePath,
            mediaType,
            1,
            "Show",
            1,
            2,
            2026,
            "1080p",
            "GROUP",
            "WEB");

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            nameof(FilterPanelViewModelTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (condition())
                return;

            await Task.Delay(10);
        }

        condition().Should().BeTrue("the asynchronous selection result should be rendered");
    }
}
