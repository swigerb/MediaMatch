using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Platform;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Platform;

public sealed class HelperToolLocatorTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Find_OnTheSearchPath_ReturnsTheFirstFullPath()
    {
        var first = _folder.AddTool("one", "ffprobe");
        _folder.AddTool("two", "ffprobe");

        Create([Folder("missing"), $"\"{Folder("one")}\"", Folder("two")])
            .Find(HelperTool.Ffprobe).Should().Be(first);
    }

    [Fact]
    public void Find_SearchPathWithRelativeEntries_UsesFullFoldersOnly()
    {
        // The test project's own output folder is the current folder, so a relative entry could match there.
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var local = Path.Combine(Directory.GetCurrentDirectory(), "helper-tool-test");
        Directory.CreateDirectory(local);
        try
        {
            File.Copy(_folder.AddTool("source", "ffmpeg"), Path.Combine(local, name), overwrite: true);
            var relative = Create([".", "", "helper-tool-test"]);
            relative.Find(HelperTool.Ffmpeg).Should().BeNull();

            Create([local]).Find(HelperTool.Ffmpeg).Should().Be(Path.Combine(local, name));
        }
        finally
        {
            Directory.Delete(local, recursive: true);
        }
    }

    [Fact]
    public void Find_NotOnTheSearchPath_UsesTheInstallFolders()
    {
        var installed = _folder.AddTool("installed", "ffmpeg");

        new HelperToolLocator(searchPath: () => null, installFolders: [Folder("installed")])
            .Find(HelperTool.Ffmpeg).Should().Be(installed);
    }

    [Fact]
    public void Find_MissingOrNotAProgram_ReturnsNull()
    {
        _folder.AddTool("one", "ffprobe", executable: false);

        Create([Folder("one"), Folder("missing")]).Find(HelperTool.Ffprobe).Should().BeNull();
    }

    [Fact]
    public void Find_ChosenTool_WinsOverTheSearchPath()
    {
        var found = _folder.AddTool("path", "ffprobe");
        var chosen = _folder.AddTool("chosen", "my-ffprobe");
        var locator = Create([Folder("path")]);
        locator.Find(HelperTool.Ffprobe).Should().Be(found);

        locator.Apply(new HelperToolSettings { FfprobePath = chosen });
        locator.Find(HelperTool.Ffprobe).Should().Be(chosen);

        // Another copy must not quietly replace a choice that stopped working.
        File.Delete(chosen);
        locator.Find(HelperTool.Ffprobe).Should().BeNull();

        locator.Apply(new HelperToolSettings());
        locator.Find(HelperTool.Ffprobe).Should().Be(found);
    }

    [Fact]
    public void Find_ScriptShell_ReturnsTheSystemShell()
    {
        var shell = Create([]).Find(HelperTool.ScriptShell);

        if (OperatingSystem.IsWindows())
            shell.Should().StartWithEquivalentOf(Environment.SystemDirectory).And.EndWith("powershell.exe");
        else
            shell.Should().Be("/bin/bash");
    }

    [Theory]
    [InlineData("ffprobe version 8.0 Copyright", 0, true)]
    [InlineData("ffmpeg version 8.0 Copyright", 0, false)]
    [InlineData("ffprobe version 8.0 Copyright", 1, false)]
    [InlineData("", 0, false)]
    public async Task WorksAsync_ChecksWhatTheProgramReports(string output, int exitCode, bool expected)
    {
        var tool = _folder.AddTool("one", "ffprobe");
        var runner = new Mock<IHelperToolRunner>();
        runner
            .Setup(service => service.RunAsync(
                It.Is<HelperToolRequest>(request => request.ToolPath == tool), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HelperToolResult(HelperToolOutcome.Exited, exitCode, output));

        (await HelperToolCheck.WorksAsync(runner.Object, HelperTool.Ffprobe, tool)).Should().Be(expected);
        (await HelperToolCheck.WorksAsync(runner.Object, HelperTool.Ffprobe, "ffprobe")).Should().BeFalse();
    }

    private string Folder(string name) => Path.Combine(_folder.Path, name);

    private static HelperToolLocator Create(string[] searchPath) =>
        new(searchPath: () => string.Join(Path.PathSeparator, searchPath), installFolders: []);
}
