using System.Text.Json;
using FluentAssertions;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Commands.Tests;

public sealed class HelperToolConfigurationTests
{
    // Any real program on this computer; the check itself is mocked.
    private static readonly string Program = Environment.ProcessPath!;

    [Theory]
    [InlineData("ffprobe_path")]
    [InlineData("ffmpeg-path")]
    public void Set_FullPathOrEmpty_IsStored(string key)
    {
        var settings = new AppSettings();

        CommandConfigurationKeys.Set(settings, key, Program);
        CommandConfigurationKeys.Get(settings, key).Should().Be(Program);

        CommandConfigurationKeys.Set(settings, key, "");
        CommandConfigurationKeys.Get(settings, key).Should().BeEmpty();
    }

    [Theory]
    [InlineData("ffprobe")]
    [InlineData("./ffprobe")]
    [InlineData("/missing/folder/ffprobe")]
    public void Set_NotAFullPathToAProgram_Throws(string value)
    {
        FluentActions.Invoking(() => CommandConfigurationKeys.Set(new AppSettings(), "ffprobe_path", value))
            .Should().Throw<ArgumentException>().WithMessage("*full path*");
    }

    [Fact]
    public void SetJson_ToolLocation_IsRefused()
    {
        var settings = new AppSettings();
        var value = JsonSerializer.SerializeToElement(Program);

        FluentActions.Invoking(() => CommandConfigurationKeys.SetJson(settings, "ffprobe_path", value))
            .Should().Throw<ArgumentException>().WithMessage("*config set*");
        settings.HelperTools.FfprobePath.Should().BeEmpty();
    }

    [Fact]
    public async Task CheckHelperToolAsync_RunsOnlyChosenTools()
    {
        var output = "ffprobe version 8.0";
        var runner = new Mock<IHelperToolRunner>();
        runner
            .Setup(service => service.RunAsync(It.IsAny<HelperToolRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new HelperToolResult(HelperToolOutcome.Exited, 0, output));

        await CommandConfigurationKeys.CheckHelperToolAsync("language", "en", runner.Object);
        await CommandConfigurationKeys.CheckHelperToolAsync("ffprobe_path", "", runner.Object);
        runner.VerifyNoOtherCalls();

        await CommandConfigurationKeys.CheckHelperToolAsync("ffprobe_path", Program, runner.Object);
        output = "something else";
        await FluentActions
            .Awaiting(() => CommandConfigurationKeys.CheckHelperToolAsync("ffprobe_path", Program, runner.Object))
            .Should().ThrowAsync<ArgumentException>().WithMessage("*not a working ffprobe*");
    }
}
