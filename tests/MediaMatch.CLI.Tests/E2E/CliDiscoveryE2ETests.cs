using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using MediaMatch.Commands;

namespace MediaMatch.CLI.Tests.E2E;

/// <summary>Help, completion and --skill as shipped by the real process.</summary>
public sealed partial class CliDiscoveryE2ETests
{
    [Fact]
    public async Task Help_ForEveryCommandPath_NamesTheMediamatchCommand()
    {
        using var host = new CliE2EHost();
        foreach (var path in new[] { string.Empty }.Concat(MediaMatchCommandLine.GetCommandPaths()))
        {
            var arguments = path.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append("--help").ToArray();

            var run = await host.RunAsync(arguments);

            run.ExitCode.Should().Be(0, run.ToString());
            var command = $"mediamatch {path}".TrimEnd();
            run.StandardOutput.Should().MatchRegex($@"Usage:\s+{Regex.Escape(command)}\s", $"'{path} --help' shows the invoked name");
            run.StandardOutput.Should().NotContainAny(["MediaMatch.CLI", "MediaMatch.App"]);
            run.StandardOutput.Should().NotContain("\u001b", "help is plain text when redirected");
        }

        host.NetworkAttempts.Should().Be(0);
    }

    [Fact]
    public async Task InfoAndContext_WithSavedCredential_ReportOnlyPublicSettings()
    {
        using var host = new CliE2EHost();
        const string marker = "SYNTHETIC-E2E-OMDB-MARKER";
        var set = await host.RunAsync("config", "set", "omdb_api_key", marker, "-o", "json");
        set.ExitCode.Should().Be(0, set.ToString());
        E2EContract.Envelope(set, "seed synthetic credential");
        set.StandardOutput.Should().NotContain(marker);

        foreach (var command in new[] { "info", "context get" })
        {
            var run = await host.RunAsync([.. command.Split(' '), "-o", "json"], environment: null);
            run.ExitCode.Should().Be(0, run.ToString());
            run.StandardOutput.Should().NotContain(marker);
            run.StandardError.Should().NotContain(marker);
            var items = E2EContract.Envelope(run, command).GetProperty("items");
            E2EContract.ShouldMatchSchema(items, command == "info" ? "info" : "context-get", command);
        }
        host.NetworkAttempts.Should().Be(0);
    }

    [Fact]
    public async Task CompletionProtocol_ReturnsCommandsAndValues()
    {
        using var host = new CliE2EHost();

        var commands = await host.RunAsync(MediaMatchCommandLine.CompletionRequestCommand, "mediamatch hist");
        var actions = await host.RunAsync(MediaMatchCommandLine.CompletionRequestCommand, "mediamatch rename --action ");
        var unfinished = await host.RunAsync(MediaMatchCommandLine.CompletionRequestCommand, "mediamatch rename --action");

        commands.ExitCode.Should().Be(0, commands.ToString());
        Lines(commands.StandardOutput).Should().Equal("history");
        Lines(actions.StandardOutput).Should().BeEquivalentTo(["move", "copy", "hardlink", "clone", "test"]);
        unfinished.ExitCode.Should().Be(0, "completing a value-less option must not crash: " + unfinished);
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("fish")]
    [InlineData("powershell")]
    public async Task CompletionScript_IsSyntacticallyValid(string shell)
    {
        using var host = new CliE2EHost();
        var run = await host.RunAsync("completion", shell);
        run.ExitCode.Should().Be(0, run.ToString());
        run.StandardOutput.Should().Contain(MediaMatchCommandLine.CompletionRequestCommand);
        run.StandardOutput.Should().Contain("mediamatch");

        var script = Path.Combine(host.Root, $"mediamatch-completion.{shell}");
        await File.WriteAllTextAsync(script, run.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal));
        var checker = shell switch
        {
            "powershell" => ("pwsh", new[]
            {
                "-NoProfile", "-NonInteractive", "-Command",
                $"$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile('{script.Replace("'", "''")}',[ref]$null,[ref]$e); " +
                "if ($e) { $e | ForEach-Object { [Console]::Error.WriteLine($_.Message) }; exit 1 }"
            }),
            "fish" => ("fish", new[] { "--no-execute", script }),
            _ => (shell, new[] { "-n", script })
        };

        // Windows 'bash' is often the WSL launcher, which cannot see Windows temp paths reliably.
        if ((OperatingSystem.IsWindows() && shell != "powershell") || !OnPath(checker.Item1))
            return;

        var (exitCode, error) = await RunCheckerAsync(checker.Item1, checker.Item2);
        exitCode.Should().Be(0, $"{checker.Item1} reports: {error}");
    }

    [Fact]
    public async Task Skill_IsSmallPlainTextWithParsableExamples()
    {
        using var host = new CliE2EHost();
        var run = await host.RunAsync("--skill");
        run.ExitCode.Should().Be(0, run.ToString());
        var skill = run.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal);
        var frontMatter = FrontMatter().Match(skill);
        frontMatter.Success.Should().BeTrue("the skill starts with name/description front matter");
        var invalid = new List<string>();
        foreach (var example in FencedInvocations(skill))
        {
            var arguments = MediaMatchCommandLine.Split(
                example.Replace("<batch-id>", Guid.NewGuid().ToString("D"), StringComparison.Ordinal));
            if (arguments[0] != "mediamatch" ||
                MediaMatchCommandLine.ParseConfiguration(arguments.Skip(1).ToArray(), host.Root).Errors.Count > 0)
            {
                invalid.Add(example);
                continue;
            }

            var help = arguments.Skip(1).ToList();
            if (!help.Contains("--help"))
                help.Add("--help");
            var invocation = await host.RunAsync(help, environment: null);
            invocation.ExitCode.Should().Be(0, $"{example}: {invocation}");
            invocation.StandardOutput.Should().Contain("mediamatch", example);
        }

        var facts = JsonSerializer.SerializeToElement(new
        {
            name = frontMatter.Groups["name"].Value,
            description = frontMatter.Groups["description"].Value,
            byteCount = Encoding.UTF8.GetByteCount(skill.TrimEnd('\n')),
            containsAnsi = skill.Contains('\u001b', StringComparison.Ordinal),
            documentedExitCodes = ExitCodeRow().Matches(skill).Select(match => int.Parse(match.Groups[1].Value)).ToArray(),
            invalidExamples = invalid
        });

        E2EContract.ShouldMatchSchema(facts, "skill", "--skill");
        FencedInvocations(skill).Should().HaveCountGreaterThan(10);
        host.NetworkAttempts.Should().Be(0);
    }

    private static IEnumerable<string> FencedInvocations(string markdown)
    {
        var inFence = false;
        foreach (var line in markdown.Split('\n').Select(line => line.Trim()))
        {
            if (line.StartsWith("```", StringComparison.Ordinal))
                inFence = !inFence;
            else if (inFence && line.StartsWith("mediamatch ", StringComparison.Ordinal))
                yield return line;
        }
    }

    private static string[] Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool OnPath(string executable) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(directory => OperatingSystem.IsWindows()
                ? new[] { Path.Combine(directory, executable + ".exe") }
                : [Path.Combine(directory, executable)])
            .Any(File.Exists);

    private static async Task<(int ExitCode, string Error)> RunCheckerAsync(string executable, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, (await stderr) + (await stdout));
    }

    [GeneratedRegex(@"\A---\nname: (?<name>[^\n]+)\ndescription: (?<description>[^\n]+)\n---\n")]
    private static partial Regex FrontMatter();

    [GeneratedRegex(@"^\| (\d+) \|", RegexOptions.Multiline)]
    private static partial Regex ExitCodeRow();
}
