using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Platform;
using MediaMatch.Infrastructure.Tests.FileSystem;

namespace MediaMatch.Infrastructure.Tests.Platform;

public sealed class HelperToolRunnerTests
{
    private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(1);
    private readonly HelperToolRunner _runner = new();

    [Fact]
    public async Task RunAsync_UnusualArguments_ReachTheToolUnchanged()
    {
        string[] arguments =
        [
            "My \"Best\" Movie.mkv", "it's here", "two  spaces", "-dash.mkv", "50% off $HOME `x`",
            @"back\slash\", "", "映画 é.mkv"
        ];

        var result = await _runner.RunAsync(Request(LongTimeout, ["echo", .. arguments]) with
        {
            Environment = new Dictionary<string, string> { ["HELPER_TOOL_TEST"] = "a \"value\"" }
        });

        result.Outcome.Should().Be(HelperToolOutcome.Exited);
        result.ExitCode.Should().Be(3);
        result.Succeeded.Should().BeFalse();
        JsonSerializer.Deserialize<string[]>(result.Output).Should().Equal(arguments);
        result.Error.Trim().Should().Be("a \"value\"");
    }

    [Fact]
    public async Task RunAsync_LargeOutputOnBothStreams_IsReadCompletely()
    {
        var result = await _runner.RunAsync(Request(LongTimeout, "flood"));

        result.Succeeded.Should().BeTrue();
        result.Output.Length.Should().BeGreaterThanOrEqualTo(2 * 1024 * 1024);
        result.Error.Length.Should().Be(result.Output.Length);
    }

    [Fact]
    public async Task RunAsync_OutputOverTheLimit_IsMarkedAsTruncated()
    {
        var result = await _runner.RunAsync(Request(LongTimeout, "flood") with { MaxOutputLength = 5000 });

        result.ExitCode.Should().Be(0);
        result.Output.Should().HaveLength(5000);
        result.OutputTruncated.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_PastTheTimeLimit_StopsTheTool()
    {
        using var folder = new TempFolder();
        var started = Path.Combine(folder.Path, "started");

        var result = await _runner.RunAsync(Request(TimeSpan.FromSeconds(15), "hang", started));

        result.Outcome.Should().Be(HelperToolOutcome.TimedOut);
        result.Succeeded.Should().BeFalse();
        await ShouldHaveStoppedAsync(started);
    }

    [Fact]
    public async Task RunAsync_Cancelled_StopsTheToolAndThrows()
    {
        using var folder = new TempFolder();
        using var cancellation = new CancellationTokenSource();
        var started = Path.Combine(folder.Path, "started");

        var run = _runner.RunAsync(Request(LongTimeout, "hang", started), cancellation.Token);
        await WaitUntilAsync(() => File.Exists(started) && new FileInfo(started).Length > 0);
        await cancellation.CancelAsync();

        await FluentActions.Awaiting(() => run).Should().ThrowAsync<OperationCanceledException>();
        await ShouldHaveStoppedAsync(started);
    }

    [Fact]
    public async Task RunAsync_FileThatIsNotAProgram_IsNotStarted()
    {
        using var folder = new TempFolder();
        var file = Path.Combine(folder.Path, "tool.exe");
        await File.WriteAllTextAsync(file, "not a program");

        // If Windows shows its "Unsupported 16-Bit Application" dialog, the start waits for a click; fail instead.
        var result = await Task.Run(() => _runner.RunAsync(new HelperToolRequest(file, [], LongTimeout)))
            .WaitAsync(LongTimeout);

        result.Outcome.Should().Be(HelperToolOutcome.NotStarted);
    }

    [WindowsFact]
    public async Task RunAsync_FileThatIsNotAProgram_LeavesTheCallersErrorModeUnchanged()
    {
        using var folder = new TempFolder();
        var file = Path.Combine(folder.Path, "tool.exe");
        await File.WriteAllTextAsync(file, "not a program");
        var before = HelperToolRunner.NativeMethods.GetThreadErrorMode();

        var run = _runner.RunAsync(new HelperToolRequest(file, [], LongTimeout));
        var after = HelperToolRunner.NativeMethods.GetThreadErrorMode();

        (await run).Outcome.Should().Be(HelperToolOutcome.NotStarted);
        after.Should().Be(before);
    }

    [Fact]
    public async Task RunAsync_NameWithoutAFolder_Throws()
    {
        await FluentActions
            .Awaiting(() => _runner.RunAsync(new HelperToolRequest("ffprobe", [], LongTimeout)))
            .Should().ThrowAsync<ArgumentException>();
    }

    private static HelperToolRequest Request(TimeSpan timeout, params string[] arguments)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(typeof(object).Assembly.Location)!,
            "..", "..", "..",
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var probe = Path.Combine(
            AppContext.BaseDirectory, "SettingsWriterProbe", "MediaMatch.SettingsWriterProbe.dll");
        return new HelperToolRequest(host, [probe, "tool", .. arguments], timeout);
    }

    private static async Task ShouldHaveStoppedAsync(string started)
    {
        File.Exists(started).Should().BeTrue("the tool should have been running");
        var id = int.Parse(await File.ReadAllTextAsync(started));
        await WaitUntilAsync(() =>
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return process.HasExited;
            }
            catch (ArgumentException)
            {
                return true;
            }
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("mediamatch_tools_").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);

    /// <summary>Creates a file that counts as an installed tool on this platform.</summary>
    public string AddTool(string folder, string name, bool executable = true)
    {
        var directory = Directory.CreateDirectory(System.IO.Path.Combine(Path, folder)).FullName;
        var file = System.IO.Path.Combine(directory, OperatingSystem.IsWindows() && executable ? name + ".exe" : name);
        File.WriteAllText(file, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, executable
                ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return file;
    }
}
