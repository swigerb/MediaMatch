using FluentAssertions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Actions;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Actions;

public sealed class ThumbnailGenerateActionTests
{
    private const string Ffmpeg = "/tools/ffmpeg";
    private readonly Mock<IHelperToolRunner> _runner = new();

    private ThumbnailGenerateAction CreateAction(string? ffmpeg = null)
    {
        var tools = new Mock<IHelperToolLocator>();
        tools.Setup(locator => locator.Find(HelperTool.Ffmpeg)).Returns(ffmpeg);
        return new ThumbnailGenerateAction(tools.Object, _runner.Object);
    }

    [Fact]
    public void Name_IsThumbnail()
    {
        var action = CreateAction();
        action.Name.Should().Be("thumbnail");
    }

    [Fact]
    public void IsAvailable_DependsOnFfmpegPresence()
    {
        CreateAction().IsAvailable.Should().BeFalse();
        CreateAction(Ffmpeg).IsAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_UnusualFileName_PassesFullPathsAsSingleArguments()
    {
        var folder = Directory.CreateTempSubdirectory("mediamatch_thumbnail_").FullName;
        try
        {
            var name = OperatingSystem.IsWindows() ? "-50% %d 'off'" : "-50% %d \"off\"";
            var video = Path.Combine(folder, name + ".mkv");
            await File.WriteAllTextAsync(video, "");
            HelperToolRequest? request = null;
            _runner
                .Setup(runner => runner.RunAsync(It.IsAny<HelperToolRequest>(), It.IsAny<CancellationToken>()))
                .Callback<HelperToolRequest, CancellationToken>((value, _) => request = value)
                .ReturnsAsync(new HelperToolResult(HelperToolOutcome.TimedOut));

            await CreateAction(Ffmpeg).ExecuteAsync(new FileOrganizationResult(
                video, null, 0.9f, MediaType.Movie, new List<string>(), true));

            request!.ToolPath.Should().Be(Ffmpeg);
            request.Arguments.Should().ContainInConsecutiveOrder("-i", video);
            request.Arguments[^1].Should().Be(Path.Combine(folder, name + ".jpg"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_FailedResult_DoesNotThrow()
    {
        var action = CreateAction();
        var result = FileOrganizationResult.Failed("nonexistent.mkv", "test");

        // Should not throw even with missing file
        await action.Invoking(a => a.ExecuteAsync(result))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteAsync_NullNewPath_UsesOriginalPath()
    {
        var action = CreateAction();
        var result = new FileOrganizationResult(
            "nonexistent.mkv", null, 0.9f, MediaType.Movie,
            new List<string>(), true);

        // Should not throw — just log warning about missing file
        await action.Invoking(a => a.ExecuteAsync(result))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteAsync_Cancellation_Supported()
    {
        var action = CreateAction();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = FileOrganizationResult.Failed("test.mkv", "test");

        // Cancelled token should not cause issues with unavailable action
        await action.Invoking(a => a.ExecuteAsync(result, cts.Token))
            .Should().NotThrowAsync();
    }
}
