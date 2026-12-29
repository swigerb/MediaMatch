using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FilterPanelViewModelTests
{
    [Fact]
    public void FilterCounts_SearchAndReload_CountsOtherCategoriesAndHandsOffOnlyVisibleFiles()
    {
        var directory = CreateTempDirectory();
        try
        {
            var song = Path.Combine(directory, "Opening.flac");
            var subtitle = Path.Combine(directory, "Opening.srt");
            var extra = Path.Combine(directory, "Closing.srt");
            foreach (var path in new[] { song, subtitle, extra })
                File.WriteAllText(path, "file");
            var vm = new FilterPanelViewModel();
            vm.AddFiles([song, subtitle, extra]);
            vm.SubtitlesLabel.Should().Be("Subtitles (2)");
            vm.SelectedFile = vm.Files[0];
            vm.IncludeSubtitles = true;
            vm.SearchText = "Opening";
            vm.SelectedFile.Should().BeNull();
            vm.MusicLabel.Should().Be("Music (1)");
            vm.SubtitlesLabel.Should().Be("Subtitles (1)");
            vm.GetFilteredFilePaths().Should().Equal(subtitle);

            vm.ClearCommand.Execute(null);
            vm.SubtitlesLabel.Should().Be("Subtitles (0)");
            vm.UseLoadedRenameFiles([song, song]);
            vm.SelectedFile = vm.FilteredFiles.Single();
            vm.SelectedTabIndex = 4;
            vm.ShellStatusMetrics.Should().Contain("Parsed Filename");
            vm.MusicLabel.Should().Be("Music (1)");
            vm.GetFilteredFilePaths().Should().Equal(song);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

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

            vm.DetailMessage.Should().NotContain("Unavailable");
            vm.DetailMessage.Should().NotContain("Select a file");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Archive" && entry.Value == "Not an archive file");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "File" && entry.Value == "Show.S01E01.mp4");
            vm.DetailEntries.Should().Contain(entry => entry.Key == "Size");

            vm.SelectedTabIndex = 1;
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "File" && entry.Value == "Show.S01E01.mp4");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "File type" && entry.Value == "MPEG-4 video");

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
                .Which.Value.Should().Be("TV Series");
            vm.DetailEntries.Should().NotContain(entry =>
                entry.Value == "TvSeries");

            await vm.LoadMediaInfoCommand.ExecuteAsync(secondPath);
            vm.MediaInfoEntries.Should().ContainSingle(entry => entry.Key == "File")
                .Which.Value.Should().Be("Show.S01E02.mkv");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Filters_CombineSearchAndSelectedMediaTypes()
    {
        var directory = CreateTempDirectory();
        try
        {
            var episodePath = Path.Combine(directory, "Show.S01E02.1080p.mkv");
            var moviePath = Path.Combine(directory, "Movie.2026.mkv");
            var songPath = Path.Combine(directory, "Artist - Song.flac");
            File.WriteAllText(episodePath, "episode");
            File.WriteAllText(moviePath, "movie");
            File.WriteAllText(songPath, "song");

            var analysis = new Mock<IMediaAnalysisService>();
            analysis.Setup(service =>
                    service.AnalyzeAsync(episodePath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateAnalysisResult(episodePath, MediaType.TvSeries));
            analysis.Setup(service =>
                    service.AnalyzeAsync(moviePath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateAnalysisResult(moviePath, MediaType.Movie));
            analysis.Setup(service =>
                    service.AnalyzeAsync(songPath, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateAnalysisResult(songPath, MediaType.Music));
            var vm = new FilterPanelViewModel(analysis.Object, null);
            vm.AddFiles([episodePath, moviePath, songPath]);
            await WaitUntilAsync(() => vm.Files.All(file => file.IsAnalyzed));

            vm.IncludeTvSeries = true;
            vm.SearchText = "S01E02";

            vm.FilteredFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(episodePath);
            vm.GetFilteredFilePaths().Should().Equal(episodePath);
            vm.FileListSummary.Should().Be("1 of 3 files");

            vm.IncludeMovies = true;
            vm.FilteredFiles.Should().ContainSingle()
                .Which.MediaType.Should().Be(MediaType.TvSeries);

            vm.SearchText = "not present";
            vm.FilteredFiles.Should().BeEmpty();
            vm.HasFilteredFiles.Should().BeFalse();
            vm.FileListSummary.Should().Be("0 of 3 files");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void FileHandoffs_CopyPathsWithoutMutationOrDuplicates()
    {
        var directory = CreateTempDirectory();
        try
        {
            var firstPath = Path.Combine(directory, "Episode.01.mkv");
            var secondPath = Path.Combine(directory, "Episode.02.mkv");
            File.WriteAllText(firstPath, "first");
            File.WriteAllText(secondPath, "second");
            var renamePaths = new List<string> { firstPath, secondPath, firstPath };
            var vm = new FilterPanelViewModel();

            vm.UseLoadedRenameFiles(renamePaths);
            vm.UseLoadedRenameFiles(renamePaths);
            vm.SearchText = "Episode.02";

            vm.Files.Should().HaveCount(2);
            vm.GetFilteredFilePaths().Should().Equal(secondPath);
            renamePaths.Should().Equal(firstPath, secondPath, firstPath);
            vm.Files.Select(file => file.FilePath)
                .Should().OnlyHaveUniqueItems();
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task SelectedFileDetails_UseFriendlyMediaArchiveAndPartValues()
    {
        var directory = CreateTempDirectory();
        try
        {
            var firstPart = Path.Combine(directory, "Movie.part1.rar");
            var secondPart = Path.Combine(directory, "Movie.part2.rar");
            File.WriteAllText(firstPart, "first");
            File.WriteAllText(secondPart, "second");
            var result = CreateAnalysisResult(
                firstPart,
                MediaType.Movie,
                "1080p",
                null,
                null);
            var analysis = new Mock<IMediaAnalysisService>();
            analysis.Setup(service =>
                    service.AnalyzeAsync(firstPart, It.IsAny<CancellationToken>()))
                .ReturnsAsync(result);
            analysis.Setup(service =>
                    service.AnalyzeAsync(secondPart, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateAnalysisResult(secondPart, MediaType.Movie));
            var vm = new FilterPanelViewModel(analysis.Object, null);
            vm.AddFiles([firstPart, secondPart]);
            vm.SelectedFile = vm.Files[0];
            await WaitUntilAsync(() => vm.MediaInfoEntries.Any(
                entry => entry.Key == "Quality" && entry.Value == "1080p HD"));

            vm.SelectedTabIndex = 0;
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Archive" && entry.Value == "RAR archive");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Contents" && entry.Value.Contains("never extracted"));

            vm.SelectedTabIndex = 2;
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Multipart" && entry.Value == "Yes");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Part" && entry.Value == "1");
            vm.DetailEntries.Should().Contain(entry =>
                entry.Key == "Total parts" && entry.Value == "2");

            vm.SelectedTabIndex = 4;
            vm.MediaInfoEntries.Should().Contain(entry =>
                entry.Key == "Media type" && entry.Value == "Movie");
            vm.MediaInfoEntries.Should().Contain(entry =>
                entry.Key == "Quality" && entry.Value == "1080p HD" &&
                entry.ToString() == "Quality: 1080p HD");
            vm.MediaInfoEntries.Should().Contain(entry =>
                entry.Key == "Release group" && entry.Value == "\u2014");
            vm.MediaInfoEntries.Should().NotContain(entry =>
                entry.Key == "MediaType" || entry.Key == "ReleaseGroup");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void FormatVideoQuality_CoversEveryProductionEnumName()
    {
        var expected = new Dictionary<string, string>
        {
            [nameof(VideoQuality.Unknown)] = "\u2014",
            [nameof(VideoQuality.SD)] = "Standard definition",
            [nameof(VideoQuality.HD720p)] = "720p HD",
            [nameof(VideoQuality.HD1080p)] = "1080p HD",
            [nameof(VideoQuality.UHD4K)] = "4K UHD",
            [nameof(VideoQuality.UHD8K)] = "8K UHD"
        };

        expected.Keys.Should().BeEquivalentTo(Enum.GetNames<VideoQuality>());
        foreach (var pair in expected)
            FilterPanelViewModel.FormatVideoQuality(pair.Key).Should().Be(pair.Value);
    }

    [Fact]
    public async Task RealAnalysis_UsesFriendlyQualityAndEmDashForMissingMetadata()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "Barry.S04E02.1080p.mp4");
            File.WriteAllText(path, "episode");
            var vm = new FilterPanelViewModel(new MediaAnalysisService(), null);
            vm.AddFiles([path]);
            vm.SelectedFile = vm.Files[0];

            await WaitUntilAsync(() => vm.MediaInfoEntries.Any(
                entry => entry.Key == "Quality" && entry.Value == "1080p HD"));

            vm.MediaInfoEntries.Should().Contain(entry =>
                entry.Key == "Quality" && entry.Value == "1080p HD");
            vm.MediaInfoEntries.Should().Contain(entry =>
                entry.Key == "Year" && entry.Value == "\u2014");
            vm.MediaInfoEntries.Should().Contain(entry =>
                entry.Key == "Release group" && entry.Value == "\u2014");
            vm.MediaInfoEntries.Should().NotContain(entry =>
                entry.Value.Contains("HD1080p", StringComparison.Ordinal) ||
                entry.Value == "-");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static MediaAnalysisResult CreateAnalysisResult(
        string filePath,
        MediaType mediaType,
        string? quality = "1080p",
        string? releaseGroup = "GROUP",
        int? year = 2026) =>
        new(
            filePath,
            mediaType,
            1,
            "Show",
            1,
            2,
            year,
            quality,
            releaseGroup,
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
        for (var attempt = 0; attempt < 6_000; attempt++)
        {
            if (condition())
                return;

            await Task.Delay(10);
        }

        condition().Should().BeTrue("the asynchronous selection result should be rendered");
    }
}
