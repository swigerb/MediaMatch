using FluentAssertions;
using MediaMatch.Commands;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Commands.Tests;

public sealed class MediaMatchCommandLineTests
{
    [Fact]
    public async Task InvokeAsync_ArgvAndQuotedConsoleInput_ProduceEquivalentRequest()
    {
        using var directory = TempDirectory.Create();
        var movie = Path.Combine(directory.Path, "Dune 2021.mkv");
        await File.WriteAllTextAsync(movie, "synthetic");
        var argvExecutor = new RecordingExecutor();
        var stringExecutor = new RecordingExecutor();
        var catalog = Catalog("tmdb", episodeProviders: []);
        var argvRunner = new MediaMatchCommandLine(argvExecutor, catalog);
        var stringRunner = new MediaMatchCommandLine(stringExecutor, catalog);
        var argv = new[]
        {
            "rename", "--path", movie, "--output", directory.Path,
            "--movie-api", "tmdb", "--id-tmdb", "438631",
            "--dry-run", "--format", "json"
        };

        var argvExit = await argvRunner.InvokeAsync(
            argv,
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);
        var commandLine = string.Join(
            ' ',
            argv.Select(argument => argument.Any(char.IsWhiteSpace)
                ? $"\"{argument}\""
                : argument));
        var stringExit = await stringRunner.InvokeAsync(
            commandLine,
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        argvExit.Should().Be(MediaMatchExitCodes.Success);
        stringExit.Should().Be(MediaMatchExitCodes.Success);
        argvExecutor.Request.Should().BeEquivalentTo(stringExecutor.Request);
        argvExecutor.Request.Should().BeOfType<RenameRequest>()
            .Which.Output.Format.Should().Be(CommandOutputFormat.Json);
    }

    [Fact]
    public async Task InvokeAsync_JsonAliasAndQuiet_PreserveLegacyFormatRequest()
    {
        using var directory = TempDirectory.Create();
        var legacyExecutor = new RecordingExecutor();
        var aliasExecutor = new RecordingExecutor();
        var catalog = Catalog("tmdb", episodeProviders: []);
        var legacy = new MediaMatchCommandLine(legacyExecutor, catalog);
        var alias = new MediaMatchCommandLine(aliasExecutor, catalog);
        var baseArguments = new[]
        {
            "match", "--path", directory.Path, "--provider", "tmdb",
            "--provider-id", "438631"
        };

        await legacy.InvokeAsync(
            [.. baseArguments, "--format", "json", "--quiet"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);
        await alias.InvokeAsync(
            [.. baseArguments, "--json", "--quiet"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        legacyExecutor.Request.Should().BeEquivalentTo(aliasExecutor.Request);
        aliasExecutor.Request!.Output.Should().Be(
            new CommandOutputOptions(
                CommandOutputFormat.Json,
                Quiet: true,
                Verbose: false,
                NoStyle: false,
                Batch: false,
                IgnoreConfiguration: false));
    }

    [Fact]
    public async Task InvokeAsync_UnregisteredProvider_ReturnsUsageWithoutExecution()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            [
                "match",
                "--path",
                directory.Path,
                "--provider",
                "not-registered",
                "--candidate",
                "1"
            ],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().ContainSingle()
            .Which.Should().Contain("not registered");
    }

    [Fact]
    public async Task InvokeAsync_ProviderRegisteredAfterConstruction_IsAccepted()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var catalog = Catalog("Future Provider", episodeProviders: []);
        var runner = new MediaMatchCommandLine(executor, catalog);

        var exitCode = await runner.InvokeAsync(
            [
                "match",
                "--path",
                directory.Path,
                "--movie-api",
                "Future Provider",
                "--id-tmdb",
                "42"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        ((MatchRequest)executor.Request!).ProviderSelection!.MovieProvider
            .Should().Be("Future Provider");
    }

    [Fact]
    public async Task InvokeAsync_ReviewedPlanOverrides_AreRejectedBeforeExecution()
    {
        using var directory = TempDirectory.Create();
        var plan = Path.Combine(directory.Path, "reviewed.json");
        await File.WriteAllTextAsync(plan, "{}");
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            [
                "rename",
                "--plan",
                plan,
                "--path",
                directory.Path,
                "--dry-run"
            ],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().ContainSingle()
            .Which.Should().Contain("--plan cannot be combined");
    }

    [Fact]
    public async Task InvokeAsync_RelativePaths_UseInvocationDirectoryWithoutChangingProcessCwd()
    {
        using var directory = TempDirectory.Create();
        var processCwd = Directory.GetCurrentDirectory();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["scan", "--path", "."],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        Directory.GetCurrentDirectory().Should().Be(processCwd);
        ((ScanRequest)executor.Request!).Paths.Should().Equal(".");
        executor.Context!.WorkingDirectory.Should().Be(directory.Path);
    }

    [Fact]
    public async Task InvokeAsync_EmitsOrderedStructuredCompletionEvent()
    {
        using var directory = TempDirectory.Create();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            new RecordingExecutor(),
            Catalog("tmdb", episodeProviders: []));

        await runner.InvokeAsync(
            ["scan", "--path", directory.Path],
            output,
            new RecordingInteraction(),
            directory.Path);

        var completion = output.Events.Should().ContainSingle()
            .Which.Should().BeOfType<CommandResultEvent>().Which;
        completion.Sequence.Should().BeGreaterThan(0);
        completion.Result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
    }

    private static RegisteredDataSourceCatalog Catalog(
        string movie,
        IEnumerable<string> episodeProviders) =>
        new(
            [new MovieProvider(movie)],
            episodeProviders.Select(name => new EpisodeProvider(name)));

    private sealed class RecordingExecutor : ICommandExecutor
    {
        public CommandRequest? Request { get; private set; }

        public CommandExecutionContext? Context { get; private set; }

        public Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            Context = context;
            return Task.FromResult(
                CommandExecutionResult.Success(request.Command, Array.Empty<object>()));
        }
    }

    private sealed class RecordingOutput : IConsoleOutput
    {
        public List<CommandOutputEvent> Events { get; } = [];

        public CommandExecutionResult? Result =>
            Events.OfType<CommandResultEvent>().LastOrDefault()?.Result;

        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(outputEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingInteraction : ICommandInteraction
    {
        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Tests must not prompt.");

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Tests must not prompt.");
    }

    private sealed class MovieProvider(string name) : IMovieProvider
    {
        public string Name => name;

        public Task<IReadOnlyList<Movie>> SearchAsync(
            string query,
            int? year = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Movie>>([]);

        public Task<MovieInfo> GetMovieInfoAsync(
            Movie movie,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class EpisodeProvider(string name) : IEpisodeProvider
    {
        public string Name => name;

        public Task<IReadOnlyList<SearchResult>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SearchResult>>([]);

        public Task<SeriesInfo> GetSeriesInfoAsync(
            SearchResult episode,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            SearchResult series,
            SortOrder sortOrder = SortOrder.Airdate,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Episode>>([]);
    }

    private sealed class TempDirectory : IDisposable
    {
        private TempDirectory(string path)
        {
            Path = path;
        }

        public string Path { get; }

        public static TempDirectory Create() =>
            new(Directory.CreateTempSubdirectory("mediamatch_commands_").FullName);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
