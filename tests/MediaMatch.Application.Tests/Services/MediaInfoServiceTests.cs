using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class MediaInfoServiceTests
{
    private const string Ffprobe = "/tools/ffprobe";
    private readonly Mock<IHelperToolLocator> _tools = new();
    private readonly Mock<IHelperToolRunner> _runner = new();
    private readonly MediaInfoService _service;

    public MediaInfoServiceTests()
    {
        _service = new MediaInfoService(_tools.Object, _runner.Object);
    }

    [Fact]
    public async Task GetMediaInfoAsync_NonExistentFile_ReturnsNull()
    {
        var result = await _service.GetMediaInfoAsync(@"C:\nonexistent\video.mkv");

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetMediaInfoAsync_WithoutFfprobe_ReturnsNullAndStartsNothing()
    {
        using var file = new VideoFile("video.mkv");

        (await _service.GetMediaInfoAsync(file.Path)).Should().BeNull();
        (await _service.IsAvailableAsync()).Should().BeFalse();
        _runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetMediaInfoAsync_UnusualFileName_PassesTheFullPathAsOneArgument()
    {
        using var file = new VideoFile(OperatingSystem.IsWindows() ? "-a 'b' %d.mkv" : "-a \"b\" %d.mkv");
        HelperToolRequest? request = null;
        SetupRun(new HelperToolResult(
            HelperToolOutcome.Exited, 0, """{"streams":[{"codec_type":"video","codec_name":"hevc"}]}"""),
            value => request = value);

        var result = await _service.GetMediaInfoAsync(file.Path);

        result!.VideoStreams.Should().ContainSingle().Which["CodecName"].Should().Be("hevc");
        request!.ToolPath.Should().Be(Ffprobe);
        request.Arguments.Should().EndWith(["-i", file.Path]);
        request.Timeout.Should().BePositive();
    }

    [Theory]
    [InlineData(HelperToolOutcome.TimedOut, -1)]
    [InlineData(HelperToolOutcome.NotStarted, -1)]
    [InlineData(HelperToolOutcome.Exited, 1)]
    public async Task GetMediaInfoAsync_ToolGivesNoDetails_ReturnsNull(HelperToolOutcome outcome, int exitCode)
    {
        using var file = new VideoFile("video.mkv");
        SetupRun(new HelperToolResult(outcome, exitCode));

        (await _service.GetMediaInfoAsync(file.Path)).Should().BeNull();
    }

    [Fact]
    public async Task PreviewAsync_UnchangedFile_ReadsDetailsOnce()
    {
        using var file = new VideoFile("Barry.mkv");
        SetupDetails();
        var pipeline = new Mock<IMatchingPipeline>();
        pipeline
            .Setup(service => service.ProcessAsync(file.Path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchResult(MediaType.Movie, 0.95f, "Fixture", Movie: new Movie("Barry", 2018)));
        var preview = new RenamePreviewService(
            pipeline.Object, new ScribanExpressionEngine(), mediaInfoService: _service);

        var first = await preview.PreviewAsync([file.Path], "{n} {resolution}");
        var second = await preview.PreviewAsync([file.Path], "{n} {resolution}");

        first.Single().NewPath.Should().Contain("1080p");
        second.Single().NewPath.Should().Be(first.Single().NewPath);
        VerifyRuns(1);
    }

    [Fact]
    public async Task GetMediaInfoAsync_SizeOrTimeOrToolChanged_ReadsAgain()
    {
        using var file = new VideoFile("video.mkv");
        SetupDetails();
        await _service.GetMediaInfoAsync(file.Path);

        var time = File.GetLastWriteTimeUtc(file.Path);
        File.WriteAllText(file.Path, "longer");
        File.SetLastWriteTimeUtc(file.Path, time);
        await _service.GetMediaInfoAsync(file.Path);
        VerifyRuns(2);

        File.SetLastWriteTimeUtc(file.Path, time.AddMinutes(1));
        await _service.GetMediaInfoAsync(file.Path);
        VerifyRuns(3);

        _tools.Setup(tools => tools.Find(HelperTool.Ffprobe)).Returns("/other/ffprobe");
        await _service.GetMediaInfoAsync(file.Path);
        VerifyRuns(4);

        await _service.GetMediaInfoAsync(file.Path);
        VerifyRuns(4);
    }

    [Fact]
    public async Task GetMediaInfoAsync_AfterAFailure_TriesAgain()
    {
        using var file = new VideoFile("video.mkv");
        SetupRun(new HelperToolResult(HelperToolOutcome.TimedOut));
        (await _service.GetMediaInfoAsync(file.Path)).Should().BeNull();

        SetupDetails();
        (await _service.GetMediaInfoAsync(file.Path)).Should().NotBeNull();
    }

    [Fact]
    public async Task GetMediaInfoAsync_ManyFilesAtOnce_KeepsEachFilesDetails()
    {
        using var folder = new VideoFile("0.mkv");
        var paths = Enumerable.Range(0, 200)
            .Select(index => Path.Combine(Path.GetDirectoryName(folder.Path)!, $"{index}.mkv"))
            .ToArray();
        foreach (var path in paths)
            File.WriteAllText(path, "");
        _tools.Setup(tools => tools.Find(HelperTool.Ffprobe)).Returns(Ffprobe);
        _runner
            .Setup(runner => runner.RunAsync(It.IsAny<HelperToolRequest>(), It.IsAny<CancellationToken>()))
            .Returns<HelperToolRequest, CancellationToken>(async (request, _) =>
            {
                await Task.Yield();
                var name = Path.GetFileNameWithoutExtension(request.Arguments[^1]);
                return new HelperToolResult(
                    HelperToolOutcome.Exited, 0, $$"""{"format":{"nb_streams":{{name}} } }""");
            });

        await Parallel.ForEachAsync(paths.Concat(paths), async (path, ct) =>
        {
            var details = await _service.GetMediaInfoAsync(path, ct);
            details!.General["NbStreams"].Should().Be(Path.GetFileNameWithoutExtension(path));
        });
    }

    [Fact]
    public async Task PreviewAsync_FfprobeTimesOut_StillMatchesTheFile()
    {
        using var file = new VideoFile("Barry.mkv");
        SetupRun(new HelperToolResult(HelperToolOutcome.TimedOut));
        var pipeline = new Mock<IMatchingPipeline>();
        pipeline
            .Setup(service => service.ProcessAsync(file.Path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchResult(MediaType.Movie, 0.95f, "Fixture", Movie: new Movie("Barry", 2018)));
        var preview = new RenamePreviewService(
            pipeline.Object, new ScribanExpressionEngine(), mediaInfoService: _service);

        var results = await preview.PreviewAsync([file.Path], "{n} ({y}) {resolution}");

        var result = results.Should().ContainSingle().Subject;
        result.MatchConfidence.Should().Be(0.95f);
        result.MediaType.Should().Be(MediaType.Movie);
        result.Warnings.Should().Contain(warning => warning.Contains("resolution"));
        _runner.VerifyAll();
    }

    private void SetupDetails() => SetupRun(new HelperToolResult(
        HelperToolOutcome.Exited,
        0,
        """{"streams":[{"codec_type":"video","codec_name":"hevc","width":1920,"height":1080}]}"""));

    private void VerifyRuns(int count) => _runner.Verify(
        runner => runner.RunAsync(It.IsAny<HelperToolRequest>(), It.IsAny<CancellationToken>()),
        Times.Exactly(count));

    private void SetupRun(HelperToolResult result, Action<HelperToolRequest>? observe = null)
    {
        _tools.Setup(tools => tools.Find(HelperTool.Ffprobe)).Returns(Ffprobe);
        _runner
            .Setup(runner => runner.RunAsync(It.IsAny<HelperToolRequest>(), It.IsAny<CancellationToken>()))
            .Callback<HelperToolRequest, CancellationToken>((request, _) => observe?.Invoke(request))
            .ReturnsAsync(result);
    }

    private sealed class VideoFile : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("mediamatch_probe_").FullName;

        public VideoFile(string name)
        {
            Path = System.IO.Path.Combine(_folder, name);
            File.WriteAllText(Path, "");
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void MediaInfoResult_GetAllProperties_IncludesAllStreams()
    {
        var result = new MediaInfoResult
        {
            FilePath = @"C:\test\video.mkv",
            General = new Dictionary<string, string>
            {
                ["Format"] = "Matroska",
                ["Duration"] = "7200.000"
            },
            VideoStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "hevc",
                    ["Width"] = "3840",
                    ["Height"] = "2160"
                }
            ],
            AudioStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "truehd",
                    ["Channels"] = "8"
                }
            ],
            TextStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "subrip",
                    ["Tags.Language"] = "eng"
                }
            ]
        };

        var allProps = result.GetAllProperties().ToList();

        allProps.Should().Contain(kv => kv.Key == "General.Format" && kv.Value == "Matroska");
        allProps.Should().Contain(kv => kv.Key == "Video[0].CodecName" && kv.Value == "hevc");
        allProps.Should().Contain(kv => kv.Key == "Audio[0].CodecName" && kv.Value == "truehd");
        allProps.Should().Contain(kv => kv.Key == "Text[0].CodecName" && kv.Value == "subrip");
        result.StreamCount.Should().Be(3);
    }

    [Fact]
    public void MediaInfoResult_ExportAsText_FormatsCorrectly()
    {
        var result = new MediaInfoResult
        {
            FilePath = @"C:\test\movie.mkv",
            General = new Dictionary<string, string> { ["Format"] = "Matroska" },
            VideoStreams = [new Dictionary<string, string> { ["CodecName"] = "hevc" }],
            AudioStreams = [],
            TextStreams = []
        };

        var text = result.ExportAsText();

        text.Should().Contain("File: C:\\test\\movie.mkv");
        text.Should().Contain("--- General ---");
        text.Should().Contain("Format: Matroska");
        text.Should().Contain("--- Video #1 ---");
        text.Should().Contain("CodecName: hevc");
    }

    [Fact]
    public void MediaInfoResult_Empty_HasZeroStreams()
    {
        var result = new MediaInfoResult();

        result.StreamCount.Should().Be(0);
        result.GetAllProperties().Should().BeEmpty();
    }
}
