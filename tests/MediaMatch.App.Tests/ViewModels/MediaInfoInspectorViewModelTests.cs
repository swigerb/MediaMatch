using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class MediaInfoInspectorViewModelTests
{
    private readonly Mock<IMediaInfoService> _mediaInfoServiceMock = new();

    private static MediaInfoResult CreateSampleResult() => new()
    {
        FilePath = @"C:\video\sample.mkv",
        General = new Dictionary<string, string>
        {
            ["Format"] = "Matroska",
            ["Duration"] = "1:30:00",
            ["FileSize"] = "4.2 GB"
        },
        VideoStreams =
        [
            new Dictionary<string, string>
            {
                ["Codec"] = "HEVC",
                ["Resolution"] = "3840x2160",
                ["BitDepth"] = "10"
            }
        ],
        AudioStreams =
        [
            new Dictionary<string, string>
            {
                ["Codec"] = "DTS-HD MA",
                ["Channels"] = "7.1",
                ["Language"] = "English"
            }
        ],
        TextStreams =
        [
            new Dictionary<string, string>
            {
                ["Codec"] = "SubRip",
                ["Language"] = "English"
            }
        ]
    };

    [Fact]
    public async Task LoadFile_PopulatesAllProperties()
    {
        var result = CreateSampleResult();
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(@"C:\video\sample.mkv", It.IsAny<CancellationToken>())).ReturnsAsync(result);

        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\sample.mkv");
        vm.FilePath.Should().Be(@"C:\video\sample.mkv");
        vm.IsLoading.Should().BeFalse();
        vm.ErrorMessage.Should().BeEmpty();
        vm.HasResult.Should().BeTrue();

        vm.GeneralProperties.Should().HaveCount(3);
        vm.GeneralProperties[0].Key.Should().Be("Format");
        vm.GeneralProperties[0].Value.Should().Be("Matroska");

        vm.VideoStreams.Should().HaveCount(1);
        vm.VideoStreams[0].Name.Should().Be("Video #1");
        vm.VideoStreams[0].Properties.Should().HaveCount(3);

        vm.AudioStreams.Should().HaveCount(1);
        vm.AudioStreams[0].Name.Should().Be("Audio #1");
        vm.AudioStreams[0].Properties.Should().HaveCount(3);

        vm.TextStreams.Should().HaveCount(1);
        vm.TextStreams[0].Name.Should().Be("Text #1");
        vm.TextStreams[0].Properties.Should().HaveCount(2);
    }

    [Fact]
    public async Task LoadFile_FfprobeUnavailable_SetsErrorMessage()
    {
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\sample.mkv");
        vm.IsFfprobeAvailable.Should().BeFalse();
        vm.ErrorMessage.Should().Contain("ffprobe");
        vm.ErrorMessage.Should().Contain("ffmpeg.org");
        vm.HasResult.Should().BeFalse();
        vm.GeneralProperties.Should().BeEmpty();
    }

    [Fact]
    public async Task LoadFile_NullResult_ShowsError()
    {
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoResult?)null);

        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\notamedia.txt");
        vm.ErrorMessage.Should().Contain("Could not read");
        vm.HasResult.Should().BeFalse();
    }

    [Fact]
    public async Task LoadFile_ServiceThrows_ShowsError()
    {
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\broken.mkv");
        vm.ErrorMessage.Should().Contain("boom");
        vm.IsLoading.Should().BeFalse();
        vm.HasResult.Should().BeFalse();
    }

    [Fact]
    public async Task CopyToClipboard_WithResult_CallsExportAsText()
    {
        var result = CreateSampleResult();
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);

        string? copiedText = null;
        var vm = new TestableMediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, t => copiedText = t);
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\sample.mkv");
        vm.CopyToClipboardCommand.Execute(null);
        copiedText.Should().NotBeNullOrEmpty();
        copiedText.Should().Contain("File: C:\\video\\sample.mkv");
        copiedText.Should().Contain("Format: Matroska");
        copiedText.Should().Contain("Codec: HEVC");
        vm.CopyStatus.Should().Be("Copied!");
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\another.mkv");
        vm.CopyStatus.Should().BeEmpty();
    }

    [Fact]
    public async Task CopyToClipboard_BusyClipboard_ReplacesSuccessAndRetainsInspection()
    {
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateSampleResult());
        var busy = false;
        var vm = new TestableMediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, _ =>
        {
            if (busy)
                throw new System.Runtime.InteropServices.COMException();
        });
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\sample.mkv");
        vm.CopyToClipboardCommand.Execute(null);
        busy = true;
        vm.CopyToClipboardCommand.Execute(null);
        vm.CopyStatus.Should().Contain("Could not copy").And.NotContain("Copied!");
        vm.HasResult.Should().BeTrue();
    }

    [Fact]
    public void CopyToClipboard_WithoutResult_DoesNothing()
    {
        string? copiedText = null;
        var vm = new TestableMediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, t => copiedText = t);
        vm.CopyToClipboardCommand.Execute(null);
        copiedText.Should().BeNull();
    }

    [Fact]
    public async Task LoadFile_EmptyPath_DoesNothing()
    {
        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);
        await vm.LoadFileCommand.ExecuteAsync("");
        vm.FilePath.Should().BeEmpty();
        _mediaInfoServiceMock.Verify(s => s.IsAvailableAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LoadFile_SecondLoad_ClearsPreviousData()
    {
        var result1 = CreateSampleResult();
        var result2 = new MediaInfoResult
        {
            FilePath = @"C:\video\other.mp4",
            General = new Dictionary<string, string> { ["Format"] = "MP4" },
            VideoStreams = [],
            AudioStreams = [],
            TextStreams = []
        };

        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mediaInfoServiceMock.SetupSequence(s => s.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result1)
            .ReturnsAsync(result2);

        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);
        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\sample.mkv");
        vm.VideoStreams.Should().HaveCount(1);

        await vm.LoadFileCommand.ExecuteAsync(@"C:\video\other.mp4");

        // Assert — previous video streams cleared
        vm.GeneralProperties.Should().HaveCount(1);
        vm.GeneralProperties[0].Value.Should().Be("MP4");
        vm.VideoStreams.Should().BeEmpty();
        vm.AudioStreams.Should().BeEmpty();
        vm.TextStreams.Should().BeEmpty();
    }

    [Fact]
    public async Task LoadFile_FormatsCommonFfprobeValuesAndSummary()
    {
        var result = new MediaInfoResult
        {
            FilePath = @"C:\video\sample.mkv",
            General = new Dictionary<string, string>
            {
                ["Size"] = "685624",
                ["Duration"] = "2",
                ["BitRate"] = "2742496"
            },
            VideoStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "h264",
                    ["Width"] = "1920",
                    ["Height"] = "1080",
                    ["RFrameRate"] = "24000/1001"
                }
            ],
            AudioStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "aac",
                    ["SampleRate"] = "44100",
                    ["ChannelLayout"] = "stereo"
                }
            ],
            TextStreams = []
        };
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);

        await vm.LoadFileCommand.ExecuteAsync(result.FilePath);

        vm.GeneralProperties.Single(item => item.Key == "File size").Value.Should().Be("669.6 KB");
        vm.GeneralProperties.Single(item => item.Key == "Duration").Value.Should().Be("00:00:02");
        vm.GeneralProperties.Single(item => item.Key == "Bit rate").Value.Should().Be("2.74 Mbps");
        vm.VideoStreams[0].Properties.Single(item => item.Key == "Real frame rate")
            .Value.Should().Be("23.976 fps");
        vm.AudioStreams[0].Properties.Single(item => item.Key == "Sample rate")
            .Value.Should().Be("44.1 kHz");
        vm.AudioStreams[0].ToString().Should().Be("Audio #1, AAC, 44.1 kHz, stereo");
        vm.GeneralProperties.Select(item => item.ToString()).Should().Contain("File size: 669.6 KB");
        vm.SummaryText.Should().Be("1920×1080 · H.264 · AAC stereo · 669.6 KB");
    }

    [Fact]
    public async Task ShowRawValues_ToggledOnAndOff_PreservesExactFfprobeData()
    {
        var result = new MediaInfoResult
        {
            FilePath = @"C:\video\raw.mkv",
            General = new Dictionary<string, string>
            {
                ["NbStreams"] = "3",
                ["Size"] = "685624",
                ["Duration"] = "2.000000",
                ["Tags.Title"] = "Sample title"
            },
            VideoStreams = [new Dictionary<string, string> { ["PixFmt"] = "yuv420p" }],
            AudioStreams = [],
            TextStreams = []
        };
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);
        await vm.LoadFileCommand.ExecuteAsync(result.FilePath);

        vm.ShowRawValues = true;

        vm.GeneralProperties.Should().Contain(item => item.Key == "NbStreams" && item.Value == "3");
        vm.VideoStreams.Single().Properties.Should().Contain(item => item.Key == "PixFmt" && item.Value == "yuv420p");
        vm.GeneralProperties.Should().ContainSingle(item =>
            item.Key == "Size" && item.Value == "685624");
        vm.GeneralProperties.Should().ContainSingle(item =>
            item.Key == "Duration" && item.Value == "2.000000");
        vm.GeneralProperties.Should().ContainSingle(item =>
            item.Key == "Tags.Title" && item.Value == "Sample title");

        vm.ShowRawValues = false;

        vm.GeneralProperties.Should().Contain(item => item.Key == "Stream count" && item.Value == "3");
        vm.VideoStreams.Single().Properties.Should().Contain(item => item.Key == "Pixel format" && item.Value == "yuv420p");
        vm.GeneralProperties.Should().ContainSingle(item =>
            item.Key == "File size" && item.Value == "669.6 KB");
        vm.GeneralProperties.Should().ContainSingle(item =>
            item.Key == "Duration" && item.Value == "00:00:02");
        vm.GeneralProperties.Should().ContainSingle(item =>
            item.Key == "Title" && item.Value == "Sample title");
    }

    [Fact]
    public async Task LoadFile_InvalidOrAbsentNumericTags_DoesNotFailFormatting()
    {
        var result = new MediaInfoResult
        {
            FilePath = @"C:\video\partial.mkv",
            General = new Dictionary<string, string>
            {
                ["Size"] = "not-a-number",
                ["Duration"] = "Infinity"
            },
            VideoStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "",
                    ["Width"] = "1920"
                }
            ],
            AudioStreams =
            [
                new Dictionary<string, string>
                {
                    ["SampleRate"] = "unknown"
                }
            ],
            TextStreams = []
        };
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);

        var action = () => vm.LoadFileCommand.ExecuteAsync(result.FilePath);

        await action.Should().NotThrowAsync();
        vm.GeneralProperties.Single(item => item.Key == "File size").Value
            .Should().Be("not-a-number");
        vm.GeneralProperties.Single(item => item.Key == "Duration").Value
            .Should().Be("Infinity");
        vm.AudioStreams[0].Properties.Single(item => item.Key == "Sample rate").Value
            .Should().Be("unknown");
        vm.SummaryText.Should().BeEmpty();
    }

    [Fact]
    public async Task LoadFile_WhileServiceIsReading_ReportsLoadingThenReadyState()
    {
        var completion = new TaskCompletionSource<MediaInfoResult?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaInfoServiceMock.Setup(s => s.IsAvailableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mediaInfoServiceMock.Setup(s => s.GetMediaInfoAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(completion.Task);
        var vm = new MediaInfoInspectorViewModel(_mediaInfoServiceMock.Object, null);

        var load = vm.LoadFileCommand.ExecuteAsync(@"C:\video\pending.mkv");

        vm.IsLoading.Should().BeTrue();
        vm.HasResult.Should().BeFalse();
        completion.SetResult(new MediaInfoResult
        {
            FilePath = @"C:\video\pending.mkv"
        });
        await load;
        vm.IsLoading.Should().BeFalse();
        vm.HasResult.Should().BeTrue();
    }

    /// <summary>
    /// Testable subclass that overrides clipboard access to avoid WinUI thread requirement.
    /// </summary>
    private sealed class TestableMediaInfoInspectorViewModel : MediaInfoInspectorViewModel
    {
        private readonly Action<string> _onCopy;

        public TestableMediaInfoInspectorViewModel(IMediaInfoService service, Action<string> onCopy)
            : base(service, null)
        {
            _onCopy = onCopy;
        }

        internal override void CopyTextToClipboard(string text) => _onCopy(text);
    }
}
