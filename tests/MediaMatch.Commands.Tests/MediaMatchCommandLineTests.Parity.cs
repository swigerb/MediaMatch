using System.Text;
using FluentAssertions;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands.Tests;

public sealed partial class MediaMatchCommandLineTests
{
    [Theory]
    [InlineData("-o", "json", false)]
    [InlineData("--format", "json", false)]
    [InlineData("--output-format", "json", false)]
    [InlineData("-o", "json-compact", true)]
    [InlineData("--format", "JSON-COMPACT", true)]
    public async Task InvokeAsync_OutputFormatSpellings_ProduceEquivalentJsonOptions(
        string option,
        string value,
        bool compact)
    {
        var (exitCode, executor, _) = await InvokeParityAsync(["info", option, value]);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().BeOfType<InfoRequest>();
        executor.Request!.Output.Format.Should().Be(CommandOutputFormat.Json);
        executor.Request.Output.Compact.Should().Be(compact);
    }

    [Theory]
    [InlineData(new[] { "info" }, CommandOutputFormat.Json, true)]
    [InlineData(new[] { "info", "-o", "table" }, CommandOutputFormat.Table, false)]
    [InlineData(new[] { "info", "--json" }, CommandOutputFormat.Json, false)]
    public async Task InvokeAsync_OutputEnvironment_IsDefaultThatFlagsOverride(
        string[] arguments,
        CommandOutputFormat format,
        bool compact)
    {
        var (exitCode, executor, _) = await InvokeParityAsync(
            arguments,
            name => name == CommandOutputOptions.EnvironmentVariable ? "json-compact" : null);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request!.Output.Format.Should().Be(format);
        executor.Request.Output.Compact.Should().Be(compact);
    }

    [Fact]
    public async Task InvokeAsync_ProviderAndLanguageFlags_WinOverEnvironmentAndSavedContext()
    {
        using var directory = TempDirectory.Create();
        var settings = new AppSettings();
        settings.CommandDefaults.MovieApi = "omdb";
        settings.CommandDefaults.EpisodeApi = "tmdb";
        settings.CommandDefaults.Language = "en";
        CommandContextKeys.ApplyEnvironment(settings, name => name switch
        {
            "MEDIAMATCH_PROVIDER_MOVIE" => "wikidata",
            "MEDIAMATCH_PROVIDER_EPISODE" => "tvdb",
            "MEDIAMATCH_LANGUAGE" => "fr",
            _ => null
        });

        foreach (var (type, provider) in new[] { ("movie", "tmdb"), ("episode", "tvmaze") })
        {
            var (exit, executor, _) = await InvokeParityAsync(
                ["match", directory.Path, "--media", type, $"--{type}-api", provider, "--lang", "de"],
                directory: directory.Path);
            exit.Should().Be(0);
            var request = CommandDefaultsMerger.Apply(executor.Request!, settings)
                .Should().BeOfType<MatchRequest>().Which;
            var selection = request.ProviderSelection!;
            (type == "movie" ? selection.MovieProvider : selection.EpisodeProvider).Should().Be(provider);
            request.Language.Should().Be("de");
        }
    }

    [Fact]
    public async Task InvokeAsync_InvalidOutputEnvironment_IsUsageErrorWithoutExecution()
    {
        var (exitCode, executor, output) = await InvokeParityAsync(
            ["info"],
            name => name == CommandOutputOptions.EnvironmentVariable ? "yaml" : null);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().ContainSingle()
            .Which.Should().Contain(CommandOutputOptions.EnvironmentVariable);
    }

    [Fact]
    public async Task InvokeAsync_RenameOutputAlias_MatchesOutputRootAndWarns()
    {
        using var directory = TempDirectory.Create();
        var movie = Path.Combine(directory.Path, "Dune 2021.mkv");
        await File.WriteAllTextAsync(movie, "synthetic");

        var (rootExit, rootExecutor, rootOutput) = await InvokeParityAsync(
            ["rename", movie, "--output-root", directory.Path, "--dry-run"],
            directory: directory.Path);
        var (aliasExit, aliasExecutor, aliasOutput) = await InvokeParityAsync(
            ["rename", movie, "--output", directory.Path, "--dry-run"],
            directory: directory.Path);

        rootExit.Should().Be(MediaMatchExitCodes.Success);
        aliasExit.Should().Be(MediaMatchExitCodes.Success);
        aliasExecutor.Request.Should().BeEquivalentTo(rootExecutor.Request);
        ((RenameRequest)aliasExecutor.Request!).OutputRoot.Should().Be(directory.Path);
        Warnings(rootOutput).Should().BeEmpty();
        Warnings(aliasOutput).Should().ContainSingle()
            .Which.Should().Contain("--output-root");
    }

    [Theory]
    [InlineData("--yes")]
    [InlineData("-y")]
    [InlineData("--confirm")]
    public async Task InvokeAsync_UndoConfirmAliases_AuthorizeApply(string option)
    {
        var sessionId = Guid.NewGuid();

        var (exitCode, executor, _) = await InvokeParityAsync(["undo", sessionId.ToString(), option]);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<UndoRequest>().Subject;
        request.SessionId.Should().Be(sessionId);
        request.Confirmed.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_UnconfirmedBatchUndoLast_RefusesBeforeDispatchButAllowsList()
    {
        var (exitCode, executor, output) = await InvokeParityAsync(["undo", "--last", "--batch"]);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().ContainSingle().Which.Should().Contain("--yes");

        var (listExit, listExecutor, _) = await InvokeParityAsync(["undo", "--list", "--batch"]);
        listExit.Should().Be(MediaMatchExitCodes.Success);
        listExecutor.Request.Should().BeOfType<UndoRequest>().Which.List.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_RootHelp_UsesMediamatchProgramName()
    {
        var (exitCode, _, output) = await InvokeParityAsync(["--help"]);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        Messages(output).Should().Contain("mediamatch [command]");
    }

    [Theory]
    [InlineData("history list --limit 5", typeof(HistoryListRequest), "history list")]
    [InlineData("history show 6f1c1e2a-5d1b-4f63-8a3e-2a1f5f1b7c10", typeof(HistoryShowRequest), "history show")]
    [InlineData("history export --export-format csv", typeof(HistoryExportRequest), "history export")]
    [InlineData("history clear --confirm", typeof(HistoryClearRequest), "history clear")]
    [InlineData("context get provider.movie", typeof(ContextGetRequest), "context get")]
    [InlineData("context set provider.episode tvmaze", typeof(ContextSetRequest), "context set")]
    [InlineData("context unset --all", typeof(ContextUnsetRequest), "context unset")]
    [InlineData("context key list", typeof(ContextKeyListRequest), "context key list")]
    [InlineData("template test \"{n} ({y})\" --sample movie", typeof(TemplateTestRequest), "template test")]
    [InlineData("preset list", typeof(PresetListRequest), "preset list")]
    [InlineData("preset show Default", typeof(PresetShowRequest), "preset show")]
    [InlineData("lookup movie Dune --year 2021", typeof(LookupRequest), "lookup movie")]
    [InlineData("lookup series \"Breaking Bad\"", typeof(LookupRequest), "lookup series")]
    [InlineData("lookup episodes 169 --provider tvmaze --season 1", typeof(LookupRequest), "lookup episodes")]
    [InlineData("missing . --provider tvdb --order dvd --specials --to gaps.csv", typeof(MissingEpisodesCommandRequest), "missing")]
    [InlineData("info", typeof(InfoRequest), "info")]
    [InlineData("context clear", typeof(ContextUnsetRequest), "context clear")]
    [InlineData("upgrade --check", typeof(UpgradeRequest), "upgrade")]
    public async Task InvokeAsync_ParityCommands_DispatchTypedRequests(
        string commandLine,
        Type requestType,
        string command)
    {
        var (exitCode, executor, _) = await InvokeParityAsync(MediaMatchCommandLine.Split(commandLine));

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().BeOfType(requestType);
        executor.Request!.Command.Should().Be(command);
    }

    [Theory]
    [InlineData("history list --limit 0")]
    [InlineData("history show not-a-guid")]
    [InlineData("history export --export-format xml")]
    [InlineData("context unset")]
    [InlineData("context unset language --all")]
    [InlineData("lookup movie Dune --hits 0")]
    [InlineData("lookup episodes 169")]
    [InlineData("completion tcsh")]
    [InlineData("rename --action")]
    public async Task InvokeAsync_InvalidParityArguments_AreUsageErrorsWithoutExecution(string commandLine)
    {
        var arguments = MediaMatchCommandLine.Split(commandLine);

        var (exitCode, executor, _) = await InvokeParityAsync(arguments);
        var parsed = MediaMatchCommandLine.ParseConfiguration(arguments);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        parsed.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("mediamatch history ex", "export")]
    [InlineData("mediamatch rename --action ", "clone,copy,hardlink,move,test")]
    [InlineData("mediamatch rename --action c", "clone,copy")]
    [InlineData("mediamatch rename --media m", "movie,music")]
    [InlineData("mediamatch completion ", "bash,fish,powershell,zsh")]
    [InlineData("mediamatch history list --l", "--limit")]
    public async Task InvokeAsync_CompletionRequest_ReturnsCandidates(string line, string expected)
    {
        var (exitCode, executor, output) = await InvokeParityAsync(
            [MediaMatchCommandLine.CompletionRequestCommand, line]);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().BeNull();
        Messages(output).Split('\n').Order(StringComparer.Ordinal)
            .Should().Equal(expected.Split(','));
    }

    [Fact]
    public async Task InvokeAsync_ScanHelp_ShowsOnlyCurrentOutputSpelling()
    {
        var (exitCode, _, output) = await InvokeParityAsync(["scan", "--help"]);
        exitCode.Should().Be(0);
        Messages(output).Should().Contain("mediamatch scan").And.Contain("--output-format")
            .And.NotContain("--format").And.NotContain("--json");
    }

    [Theory]
    [InlineData("mediamatch rename --preset ")]
    [InlineData("mediamatch preset show ")]
    public async Task InvokeAsync_PresetCompletion_OffersSavedNames(string line)
    {
        var (_, _, output) = await InvokeParityAsync(
            [MediaMatchCommandLine.CompletionRequestCommand, line], presets: ["Movies", "Series"]);
        Messages(output).Split('\n').Should().BeEquivalentTo(["Movies", "Series"]);
    }

    [Fact]
    public async Task InvokeAsync_ContextKeyCompletion_ListsEveryKey()
    {
        var (_, _, output) = await InvokeParityAsync(
            [MediaMatchCommandLine.CompletionRequestCommand, "mediamatch context get "]);

        Messages(output).Split('\n').Should().BeEquivalentTo(CommandContextKeys.Names);
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("fish")]
    [InlineData("powershell")]
    public async Task InvokeAsync_CompletionScript_DelegatesToHiddenCompleter(string shell)
    {
        var (exitCode, _, output) = await InvokeParityAsync(["completion", shell]);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var script = Messages(output);
        script.Should().Be(MediaMatchCommandLine.GetCompletionScript(shell));
        script.Should().Contain(MediaMatchCommandLine.CompletionRequestCommand);
        script.Should().Contain("mediamatch");
    }

    [Fact]
    public void ReadSkill_IsSmallPlainTextAndEveryExampleParses()
    {
        using var directory = TempDirectory.Create();
        var skill = MediaMatchCommandLine.ReadSkill();

        Encoding.UTF8.GetByteCount(skill).Should().BeLessThanOrEqualTo(4096);
        skill.Should().NotContain("\u001b", "the skill is plain text without ANSI styling");
        skill.Should().StartWith("---\nname: mediamatch\n");

        var examples = ExampleInvocations(skill).ToArray();
        examples.Should().HaveCountGreaterThan(10);
        foreach (var example in examples)
        {
            var arguments = MediaMatchCommandLine.Split(
                example.Replace("<batch-id>", Guid.NewGuid().ToString(), StringComparison.Ordinal));
            arguments[0].Should().Be("mediamatch");
            var parsed = MediaMatchCommandLine.ParseConfiguration(arguments.Skip(1).ToArray(), directory.Path);
            parsed.Errors.Should().BeEmpty(example);
        }
    }

    [Fact]
    public async Task InvokeAsync_SkillFlag_PrintsSkillWithoutExecution()
    {
        var (exitCode, executor, output) = await InvokeParityAsync(["--skill"]);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().BeNull();
        Messages(output).Should().Be(MediaMatchCommandLine.ReadSkill().TrimEnd('\n'));
    }

    [Fact]
    public void AgentDocumentation_MirrorsTheEmbeddedSkill()
    {
        var skill = MediaMatchCommandLine.ReadSkill();
        var body = skill[(skill.IndexOf("\n---\n", 4, StringComparison.Ordinal) + 5)..].Trim('\n');
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
            directory = directory.Parent;
        directory.Should().NotBeNull("the tests run inside the repository");

        var documentation = File.ReadAllText(Path.Combine(directory!.FullName, "docs", "cli-for-agents.md"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        documentation.Should().Contain(
            body + "\n\n## Reference",
            "docs/cli-for-agents.md starts with the exact guide printed by --skill");
    }

    [Fact]
    public async Task InvokeAsync_RootParseError_ReportsProductCommandName()
    {
        var (exitCode, _, output) = await InvokeParityAsync(["nosuch", "-o", "json"]);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        output.Result!.Command.Should().Be(MediaMatchCommandLine.ProductCommandName);
    }

    [Fact]
    public void GetCommandPaths_ListsActionCommandsOnly()
    {
        var paths = MediaMatchCommandLine.GetCommandPaths();

        paths.Should().OnlyHaveUniqueItems();
        paths.Should().Contain(
        [
            "scan", "match", "rename", "undo", "history list", "context key list",
            "lookup episodes", "template test", "info", "upgrade", "completion"
        ]);
        paths.Should().NotContain(["history", "context", "context key", "lookup", MediaMatchCommandLine.CompletionRequestCommand]);
    }

    private static IEnumerable<string> ExampleInvocations(string markdown)
    {
        var inFence = false;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence && line.StartsWith("mediamatch ", StringComparison.Ordinal))
                yield return line;
        }
    }

    private static async Task<(int ExitCode, RecordingExecutor Executor, RecordingOutput Output)> InvokeParityAsync(
        IReadOnlyList<string> arguments,
        Func<string, string?>? environment = null,
        string? directory = null,
        IReadOnlyList<string>? presets = null)
    {
        using var temp = directory is null ? TempDirectory.Create() : null;
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(executor, Catalog("tmdb", episodeProviders: ["tvmaze"]))
        {
            EnvironmentVariables = environment ?? (_ => null),
            PresetNames = presets ?? []
        };
        var exitCode = await runner.InvokeAsync(
            arguments,
            output,
            new RecordingInteraction(),
            directory ?? temp!.Path);
        return (exitCode, executor, output);
    }

    private static string Messages(RecordingOutput output) =>
        string.Join(
            '\n',
            output.Events.OfType<CommandMessageEvent>()
                .Where(message => message.Severity != CommandMessageSeverity.Warning)
                .Select(message => message.Message));

    private static IEnumerable<string> Warnings(RecordingOutput output) =>
        output.Events.OfType<CommandMessageEvent>()
            .Where(message => message.Severity == CommandMessageSeverity.Warning)
            .Select(message => message.Message);
}
