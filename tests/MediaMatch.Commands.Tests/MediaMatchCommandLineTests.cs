using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Commands.Tests;

public sealed partial class MediaMatchCommandLineTests
{
    [Theory]
    [InlineData("help", "--help")]
    [InlineData("help rename", "rename --help")]
    public async Task InvokeAsync_HelpAlias_MatchesFlagHelpWithoutExecution(
        string alias,
        string flagHelp)
    {
        using var directory = TempDirectory.Create();
        var aliasExecutor = new RecordingExecutor();
        var flagExecutor = new RecordingExecutor();
        var aliasOutput = new RecordingOutput();
        var flagOutput = new RecordingOutput();
        var catalog = Catalog("tmdb", episodeProviders: []);
        var aliasRunner = new MediaMatchCommandLine(aliasExecutor, catalog);
        var flagRunner = new MediaMatchCommandLine(flagExecutor, catalog);

        var aliasExit = await aliasRunner.InvokeAsync(
            alias,
            aliasOutput,
            new RecordingInteraction(),
            directory.Path);
        var flagExit = await flagRunner.InvokeAsync(
            flagHelp,
            flagOutput,
            new RecordingInteraction(),
            directory.Path);

        aliasExit.Should().Be(MediaMatchExitCodes.Success);
        aliasExit.Should().Be(flagExit);
        aliasExecutor.Request.Should().BeNull();
        flagExecutor.Request.Should().BeNull();
        aliasOutput.Events.OfType<CommandMessageEvent>()
            .Select(message => message.Message)
            .Should().Equal(
                flagOutput.Events.OfType<CommandMessageEvent>()
                    .Select(message => message.Message));
    }

    [Fact]
    public async Task InvokeAsync_UnknownHelpTarget_ReturnsUsageWithValidCommands()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["help", "nosuch"],
            output,
            new RecordingInteraction(),
            directory.Path);
        var parsed = MediaMatchCommandLine.ParseConfiguration(
            ["help", "nosuch"],
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().ContainSingle()
            .Which.Should().Contain("Unknown help target 'nosuch'.")
            .And.Contain("scan")
            .And.Contain("rename")
            .And.Contain("help <command>");
        parsed.Command.Should().Be("help");
        parsed.Errors.Should().Equal(output.Result.Errors);
    }

    [Theory]
    [InlineData("scan")]
    [InlineData("rename")]
    public async Task InvokeAsync_HelpAsLaterPathToken_IsDispatchedNormally(string command)
    {
        using var directory = TempDirectory.Create();
        Directory.CreateDirectory(Path.Combine(directory.Path, "help"));
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));
        var arguments = command == "rename"
            ? new[] { command, "help", "--dry-run" }
            : new[] { command, "help" };

        var exitCode = await runner.InvokeAsync(
            arguments,
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().Match<CommandRequest>(request =>
            request.Command == command);
        var paths = executor.Request switch
        {
            ScanRequest scan => scan.Paths,
            RenameRequest rename => rename.Paths,
            _ => throw new InvalidOperationException("Unexpected command request.")
        };
        paths.Should().Equal("help");
    }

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
            "--movie-format", "{n} ({y})", "--movie-directory", directory.Path,
            "--movie-api", "tmdb", "--id-tmdb", "438631",
            "--dry-run", "--lower", "--scene",
            "--replace-before", " =_", "--replace-after", "The=Release",
            "--language", "fr", "--config-ignore", "--verbose",
            "--format", "json"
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
        argvExecutor.Request.Should().BeOfType<RenameRequest>()
            .Which.Output.IgnoreConfiguration.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_ResponseFileExplicitFalseAndArrays_AreTracked()
    {
        using var directory = TempDirectory.Create();
        var movie = Path.Combine(directory.Path, "Dune.2021.mkv");
        await File.WriteAllTextAsync(movie, "synthetic");
        var response = Path.Combine(directory.Path, "response.rsp");
        await File.WriteAllTextAsync(
            response,
            """
            --dry-run=false
            --replace-before
            Matrixx=Matrix
            --replace-before
            Matrix=Final
            """);
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["rename", "--path", movie, "@response.rsp", "--json"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<RenameRequest>().Which;
        request.DryRun.Should().BeFalse();
        request.ReplacementsBefore.Should().Equal(
            ReplacementRule.Parse("Matrixx=Matrix"),
            ReplacementRule.Parse("Matrix=Final"));
        request.ExplicitOptions.Contains("dry_run").Should().BeTrue();
        request.ExplicitOptions.Contains("replace_before").Should().BeTrue();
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

    [Theory]
    [InlineData("Dune.2021.mkv", "movie", "MovieConfigured", "--movie-api")]
    [InlineData("Breaking.Bad.S01E01.1080p.mkv", "episode", "EpisodeConfigured", "--episode-api")]
    public async Task InvokeAsync_MixedDomainArgv_RoutesPerDetectedMedia(
        string fileName,
        string mediaType,
        string expectedProvider,
        string providerArgument)
    {
        using var directory = TempDirectory.Create();
        var file = Path.Combine(directory.Path, fileName);
        await File.WriteAllTextAsync(file, "synthetic");
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("MovieConfigured", ["EpisodeConfigured"]));

        var exitCode = await runner.InvokeAsync(
            [
                "match",
                "--path",
                file,
                providerArgument,
                expectedProvider
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var selection = executor.Request.Should().BeOfType<MatchRequest>()
            .Which.ProviderSelection!;
        if (mediaType == "movie")
        {
            selection.MovieProvider.Should().Be("MovieConfigured");
            selection.EpisodeProvider.Should().BeNull();
        }
        else
        {
            selection.MovieProvider.Should().BeNull();
            selection.EpisodeProvider.Should().Be("EpisodeConfigured");
        }

        var converted = ProviderSelectionConverter.Convert(
            selection,
            requestedMediaType: null,
            mediaType == "movie"
                ? MediaType.Movie
                : MediaType.TvSeries);
        converted.Should().NotBeNull();
        converted!.ProviderName.Should().Be(expectedProvider);
        converted.MediaType.Should().Be(
            mediaType == "movie" ? MediaType.Movie : MediaType.TvSeries);
    }

    [Fact]
    public async Task InvokeAsync_ProviderWithoutExactSelection_RestrictsNormalSearch()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["match", "--path", directory.Path, "--movie-api", "tmdb"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var selection = executor.Request.Should().BeOfType<MatchRequest>()
            .Which.ProviderSelection!;
        selection.MovieProvider.Should().Be("tmdb");
        ProviderSelectionConverter.Convert(selection)!.MediaType
            .Should().Be(MediaType.Movie);
    }

    [Theory]
    [InlineData(false, MediaMatchExitCodes.UsageOrConfiguration)]
    [InlineData(true, MediaMatchExitCodes.Success)]
    public async Task InvokeAsync_ProviderOnlyRename_RequiresReviewMode(
        bool dryRun,
        int expectedExitCode)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));
        var arguments = new List<string>
        {
            "rename",
            "--path",
            directory.Path,
            "--provider",
            "tmdb"
        };
        if (dryRun)
            arguments.AddRange(["--dry-run", "--no-guess"]);

        var exitCode = await runner.InvokeAsync(
            arguments,
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(expectedExitCode);
        (executor.Request is not null).Should().Be(dryRun);
    }

    [Fact]
    public async Task InvokeAsync_Verbose_EmitsTypedDiagnosticWithoutChangingResult()
    {
        using var directory = TempDirectory.Create();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            new RecordingExecutor(),
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["scan", "--path", directory.Path, "--verbose"],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        output.Events.OfType<CommandMessageEvent>().Should().ContainSingle(message =>
            message.Severity == CommandMessageSeverity.Diagnostic &&
            message.Message.Contains("command=scan", StringComparison.Ordinal) &&
            message.Message.Contains("configuration=persisted", StringComparison.Ordinal));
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
                "--provider-id",
                "42"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        ((MatchRequest)executor.Request!).ProviderSelection!.MovieProvider
            .Should().Be("Future Provider");
    }

    [Theory]
    [InlineData(@"A\x3D=C", @"A\x3D", "C")]
    [InlineData("A=B=C", "A", "B=C")]
    public async Task InvokeAsync_RenameReplaceBefore_SplitsEqualsAtCorrectBoundary(
        string argvRule,
        string expectedSearch,
        string expectedReplace)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["rename", "--path", directory.Path, "--dry-run",
             "--replace-before", argvRule],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<RenameRequest>().Which;
        request.ReplacementsBefore.Should().ContainSingle()
            .Which.Should().Be(new ReplacementRule(expectedSearch, expectedReplace));
    }

    [Fact]
    public async Task InvokeAsync_RenameReplaceBefore_PreservesOrderedRulesAndTemplate()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            [
                "rename",
                "--path",
                directory.Path,
                "--dry-run",
                "--replace-before",
                "Matrixx=MATRIX",
                "--replace-before",
                "MATRIX=Matrix",
                "--movie-format",
                "{n} ({y})"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<RenameRequest>().Which;
        request.ReplacementsBefore.Should().Equal(
            ReplacementRule.Parse("Matrixx=MATRIX"),
            ReplacementRule.Parse("MATRIX=Matrix"));
        request.MovieFormat.Should().Be("{n} ({y})");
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
            new RecordingExecutor(reportProgress: true),
            Catalog("tmdb", episodeProviders: []));

        await runner.InvokeAsync(
            ["scan", "--path", directory.Path],
            output,
            new RecordingInteraction(),
            directory.Path);

        output.Events.Select(entry => entry.Sequence).Should().Equal(1, 2, 3);
        output.Events.Select(entry => entry.OperationId).Distinct().Should().ContainSingle();
        var completion = output.Events.OfType<CommandResultEvent>()
            .Should().ContainSingle().Which;
        output.Events.Last().Should().BeSameAs(completion);
        completion.Result.ExitCode.Should().Be(MediaMatchExitCodes.Success);

        var nextOutput = new RecordingOutput();
        await runner.InvokeAsync(
            ["scan", "--path", directory.Path],
            nextOutput,
            new RecordingInteraction(),
            directory.Path);

        nextOutput.Events.Select(entry => entry.Sequence).Should().Equal(1, 2, 3);
        nextOutput.Events[0].OperationId.Should().NotBe(completion.OperationId);
    }

    [Fact]
    public async Task InvokeAsync_OmdbImdbId_RequiresValidNamespaceAndIdentifier()
    {
        using var directory = TempDirectory.Create();
        var runner = new MediaMatchCommandLine(
            new RecordingExecutor(),
            Catalog("OMDb", episodeProviders: []));

        var invalidNamespace = await runner.InvokeAsync(
            [
                "match", "--path", directory.Path, "--movie-api", "OMDb",
                "--id-tmdb", "42"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);
        var invalidImdb = await runner.InvokeAsync(
            [
                "match", "--path", directory.Path, "--movie-api", "OMDb",
                "--id-imdb", "12345"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);
        var valid = await runner.InvokeAsync(
            [
                "match", "--path", directory.Path, "--movie-api", "OMDb",
                "--id-imdb", "tt0133093"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        invalidNamespace.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        invalidImdb.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        valid.Should().Be(MediaMatchExitCodes.Success);
    }

    [Fact]
    public void Convert_ExplicitEpisodeTmdbId_AcceptsEpisodeDomain()
    {
        var options = new ProviderSelectionOptions(
            Provider: "tmdb",
            MovieProvider: null,
            EpisodeProvider: null,
            ProviderId: null,
            ImdbId: null,
            TmdbId: 1399,
            TvdbId: null,
            TvmazeId: null,
            CandidateIndex: null);

        var selection = ProviderSelectionConverter.Convert(options, "episode");

        selection.Should().NotBeNull();
        selection!.ProviderName.Should().Be("tmdb");
        selection.ProviderId.Should().Be("1399");
        selection.MediaType.Should().Be(MediaType.TvSeries);
    }

    [Fact]
    public async Task InvokeAsync_AnimeApiAndMediaAnime_RoutesPinnedAnimeProvider()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", ["AniList", "Jikan"]));

        var exitCode = await runner.InvokeAsync(
            [
                "match", "--path", directory.Path, "--media", "anime",
                "--anime-api", "anilist"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<MatchRequest>().Which;
        request.ProviderSelection!.AnimeProvider.Should().Be("anilist");
        var selection = ProviderSelectionConverter.Convert(
            request.ProviderSelection,
            request.MediaType);
        selection!.ProviderName.Should().Be("anilist");
        selection.MediaType.Should().Be(MediaType.Anime);
    }

    [Fact]
    public void Convert_DetectedEpisodeTmdbId_HasNoForcedMovieDomain()
    {
        var options = new ProviderSelectionOptions(
            Provider: null,
            MovieProvider: null,
            EpisodeProvider: null,
            ProviderId: null,
            ImdbId: null,
            TmdbId: 1399,
            TvdbId: null,
            TvmazeId: null,
            CandidateIndex: null);

        ProviderSelectionConverter.GetMediaType(options).Should().BeNull();
        ProviderSelectionConverter.Convert(options)!.MediaType.Should().BeNull();
    }

    [Fact]
    public void Convert_ExplicitMovieTmdbId_AcceptsMovieDomain()
    {
        var options = new ProviderSelectionOptions(
            Provider: "tmdb",
            MovieProvider: null,
            EpisodeProvider: null,
            ProviderId: null,
            ImdbId: null,
            TmdbId: 438631,
            TvdbId: null,
            TvmazeId: null,
            CandidateIndex: null);

        var selection = ProviderSelectionConverter.Convert(options, "movie");

        selection.Should().NotBeNull();
        selection!.ProviderName.Should().Be("tmdb");
        selection.ProviderId.Should().Be("438631");
        selection.MediaType.Should().Be(MediaType.Movie);
    }

    [Theory]
    [InlineData("--id-tmdb", "438631", "tmdb", "438631")]
    [InlineData("--id-tvdb", "81189", "tvdb", "81189")]
    [InlineData("--id-tvmaze", "82", "tvmaze", "82")]
    [InlineData("--id-imdb", "tt0133093", "omdb", "tt0133093")]
    public async Task InvokeAsync_ExternalIdOnly_InfersCanonicalProvider(
        string option,
        string identifier,
        string expectedProvider,
        string expectedId)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var catalog = new RegisteredDataSourceCatalog(
            [new MovieProvider("tmdb"), new MovieProvider("OMDb")],
            [new EpisodeProvider("tvdb"), new EpisodeProvider("tvmaze")]);
        var runner = new MediaMatchCommandLine(executor, catalog);

        var exitCode = await runner.InvokeAsync(
            ["match", "--path", directory.Path, option, identifier],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var selection = ProviderSelectionConverter.Convert(
            ((MatchRequest)executor.Request!).ProviderSelection);
        selection!.ProviderName.Should().Be(expectedProvider);
        selection.ProviderId.Should().Be(expectedId);
    }

    [Theory]
    [InlineData("--local-only")]
    [InlineData("--legacy")]
    [InlineData("--detect-only")]
    public async Task InvokeAsync_LocalOnlyAliases_CreateDetectionRequest(string option)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["match", "--path", directory.Path, option],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().BeOfType<MatchRequest>()
            .Which.DetectOnly.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_MatchHelp_ListsLocalOnlyAndCompatibilityAliases()
    {
        using var directory = TempDirectory.Create();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            new RecordingExecutor(),
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["match", "--help"],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var help = string.Join(
            Environment.NewLine,
            output.Events
                .OfType<CommandMessageEvent>()
                .Select(message => message.Message));
        help.Should().Contain("--local-only")
            .And.Contain("--legacy")
            .And.Contain("--detect-only")
            .And.Contain("filename-only detection without metadata lookup");
    }

    [Theory]
    [InlineData("--local-only")]
    [InlineData("--legacy")]
    [InlineData("--detect-only")]
    public async Task InvokeAsync_LocalOnlyWithProviderSelection_IsRejectedBeforeExecution(
        string option)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            [
                "match", "--path", directory.Path, option,
                "--provider", "tmdb", "--candidate", "1"
            ],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().Equal(
            "--local-only, --legacy, and --detect-only cannot be combined with provider selection.");
    }

    [Theory]
    [InlineData("list", true, false, false)]
    [InlineData("last", false, true, false)]
    [InlineData("session", false, false, true)]
    public async Task InvokeAsync_UndoTarget_MapsToSharedRequest(
        string target,
        bool expectedList,
        bool expectedLast,
        bool hasSession)
    {
        using var directory = TempDirectory.Create();
        var sessionId = Guid.NewGuid();
        var arguments = target switch
        {
            "list" => new[] { "undo", "--list", "--json" },
            "last" => new[] { "undo", "--last", "--yes", "--json" },
            _ => new[] { "undo", sessionId.ToString(), "--yes", "--json" }
        };
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            arguments,
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<UndoRequest>().Which;
        request.List.Should().Be(expectedList);
        request.Last.Should().Be(expectedLast);
        (request.SessionId.HasValue).Should().Be(hasSession);
        if (hasSession)
            request.SessionId.Should().Be(sessionId);
        request.Confirmed.Should().Be(target != "list");
        request.Output.Format.Should().Be(CommandOutputFormat.Json);
    }

    [Theory]
    [InlineData()]
    [InlineData("--list", "--last")]
    [InlineData("--list", "--yes")]
    [InlineData("--last", "00000000-0000-0000-0000-000000000000")]
    public async Task InvokeAsync_UndoConflictingSelectors_ReturnUsageWithSpecificError(
        params string[] flags)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["undo", .. flags, "--json"],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().NotBeEmpty();
        output.Result.Errors.Should().Contain(error =>
            flags.Contains("--list") && flags.Contains("--yes")
                ? error == "--yes cannot be combined with --list."
                : error.Contains("Specify exactly one undo target", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InvokeAsync_UndoEmptySessionId_ReturnsExactValidationError()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["undo", Guid.Empty.ToString(), "--yes", "--json"],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().Equal("Session ID cannot be empty.");
    }

    [Fact]
    public async Task InvokeAsync_UndoHelp_ListsEveryOperationAndSafetyFlag()
    {
        using var directory = TempDirectory.Create();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            new RecordingExecutor(),
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["undo", "--help"],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var help = string.Join(
            Environment.NewLine,
            output.Events.OfType<CommandMessageEvent>().Select(message => message.Message));
        help.Should().Contain("<session-id>")
            .And.Contain("--list")
            .And.Contain("--last")
            .And.Contain("--yes")
            .And.Contain("Apply the selected undo operation");
    }

    [Fact]
    public async Task InvokeAsync_RenameHits_IsPreservedForCandidateBound()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["rename", "--path", directory.Path, "--hits", "2", "--dry-run"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<RenameRequest>().Which;
        request.Hits.Should().Be(2);
        request.HitsSpecified.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_RenameNoGuessActionTest_IsAcceptedWithoutExactSelection()
    {
        using var directory = TempDirectory.Create();
        var file = Path.Combine(directory.Path, "Season.01.2026.mkv");
        await File.WriteAllTextAsync(file, "synthetic");
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["rename", "--path", file, "--no-guess", "--action", "test"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<RenameRequest>().Which;
        request.NoGuess.Should().BeTrue();
        request.Action.Should().Be(RenameAction.Test);
    }

    [Fact]
    public async Task InvokeAsync_RenameNoGuessDirectApplyWithoutSelection_IsRejected()
    {
        using var directory = TempDirectory.Create();
        var file = Path.Combine(directory.Path, "Season.01.2026.mkv");
        await File.WriteAllTextAsync(file, "synthetic");
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["rename", "--path", file, "--no-guess"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task InvokeAsync_RenameNegativeOrZeroHits_IsRejectedBeforeExecution(string hits)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["rename", "--path", directory.Path, "--hits", hits, "--dry-run"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
    }

    [Fact]
    public async Task InvokeAsync_MalformedIgnoreRegex_ReturnsUsageWithoutExecution()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["scan", "--path", directory.Path, "--ignore", "["],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.Errors.Should().ContainSingle()
            .Which.Should().Contain("Invalid --ignore regular expression");
    }

    [Fact]
    public async Task InvokeAsync_ReviewedPlanRejectsPatternShapingOptions()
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
            ["rename", "--plan", plan, "--scene", "--lower", "--hits", "2"],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
    }

    [Fact]
    public async Task InvokeAsync_CancelledExecutor_ReturnsShellCancellationCode()
    {
        using var directory = TempDirectory.Create();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            new CancelledExecutor(),
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["scan", "--path", directory.Path],
            output,
            new RecordingInteraction(),
            directory.Path,
            cancellation.Token);

        exitCode.Should().Be(MediaMatchExitCodes.Cancelled);
        output.Result!.Status.Should().Be("cancelled", "exit 130 always reports the cancelled status");
    }

    [Fact]
    public void SuccessWithItems_UsesCamelCaseJsonPayload()
    {
        var result = CommandExecutionResult.SuccessWithItems(
            "sample",
            new { ProviderId = "tt0133093", ApplyReady = true });

        result.Items!.Value.GetProperty("providerId").GetString()
            .Should().Be("tt0133093");
        result.Items.Value.GetProperty("applyReady").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData(false, MediaMatchExitCodes.OperationalFailure)]
    [InlineData(true, MediaMatchExitCodes.UsageOrConfiguration)]
    public async Task InvokeAsync_ExecutorFailure_EmitsOneSafeTypedResult(
        bool settingsFailure,
        int expectedExitCode)
    {
        using var directory = TempDirectory.Create();
        Exception failure = settingsFailure
            ? new SettingsPersistenceException("api_key=secret-token")
            : new IOException("api_key=secret-token");
        var output = new RecordingOutput();
        var logger = new RecordingLogger();
        var runner = new MediaMatchCommandLine(
            new FailingExecutor(failure),
            Catalog("tmdb", episodeProviders: []),
            logger);

        var exitCode = await runner.InvokeAsync(
            ["scan", "--path", directory.Path],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(expectedExitCode);
        output.Events.Select(entry => entry.Sequence).Should().Equal(1, 2);
        var result = output.Events.OfType<CommandResultEvent>()
            .Should().ContainSingle().Which.Result;
        result.Command.Should().Be("scan");
        result.Status.Should().Be("error");
        result.ExitCode.Should().Be(expectedExitCode);
        result.EffectiveErrors.Should().ContainSingle()
            .Which.Should().Contain("diagnostics").And.NotContain("secret-token");
        logger.Messages.Should().ContainSingle()
            .Which.Should().Contain(failure.GetType().Name).And.NotContain("secret-token");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InvokeAsync_MediaAndReplaceBefore_PreserveBothConstraints(
        bool providerSelection,
        bool exactSelection)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", ["tvdb"]));
        var arguments = new List<string>
        {
            "rename",
            "--path",
            directory.Path,
            "--media",
            "movie",
            "--replace-before",
            "Matrixx=Matrix",
            "--dry-run"
        };
        if (providerSelection)
        {
            arguments.AddRange(["--provider", exactSelection ? "tmdb" : "tmdb"]);
            if (exactSelection)
                arguments.AddRange(["--provider-id", "438631"]);
        }

        var exitCode = await runner.InvokeAsync(
            arguments,
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<RenameRequest>().Which;
        request.MediaType.Should().Be("movie");
        request.ReplacementsBefore.Should().ContainSingle()
            .Which.Should().Be(ReplacementRule.Parse("Matrixx=Matrix"));
        if (providerSelection)
        {
            var selection = ProviderSelectionConverter.Convert(
                request.ProviderSelection,
                request.MediaType);
            selection.Should().NotBeNull();
            selection!.ProviderName.Should().Be("tmdb");
            selection.ProviderId.Should().Be(
                exactSelection ? "438631" : null);
        }
        else
        {
            request.ProviderSelection.Should().BeNull();
        }
    }

    [Fact]
    public async Task InvokeAsync_ExplicitEpisodeTmdbIdArgv_IsAccepted()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", ["tmdb"]));

        var exitCode = await runner.InvokeAsync(
            [
                "match",
                "--path",
                directory.Path,
                "--media",
                "episode",
                "--id-tmdb",
                "1399"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        var request = executor.Request.Should().BeOfType<MatchRequest>().Which;
        request.MediaType.Should().Be("episode");
        request.ProviderSelection.Should().NotBeNull();
        request.ProviderSelection!.TmdbId.Should().Be(1399);
    }

    [Fact]
    public async Task InvokeAsync_MixedProviderDefaultsDirectRename_IsRejectedBeforeExecution()
    {
        using var directory = TempDirectory.Create();
        var source = Path.Combine(directory.Path, "Dune.2021.mkv");
        await File.WriteAllTextAsync(source, "synthetic");
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("MovieConfigured", ["EpisodeConfigured"]));

        var exitCode = await runner.InvokeAsync(
            [
                "rename",
                "--path",
                source,
                "--movie-api",
                "MovieConfigured",
                "--json"
            ],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.EffectiveErrors.Should().ContainSingle()
            .Which.Should().Contain("Provider-only rename is restricted")
            .And.Contain("--dry-run");
        (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
    }

    [Fact]
    public async Task InvokeAsync_MixedProviderAndIdCombination_IsRejectedBeforeExecution()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("MovieConfigured", ["EpisodeConfigured"]));

        var exitCode = await runner.InvokeAsync(
            [
                "match",
                "--path",
                directory.Path,
                "--movie-api",
                "MovieConfigured",
                "--episode-api",
                "EpisodeConfigured",
                "--id-tmdb",
                "438631",
                "--json"
            ],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.EffectiveErrors.Should().NotBeEmpty();
    }

    [Fact]
    public async Task InvokeAsync_ExplicitEpisodeImdbIdArgv_IsRejectedWithDomainConflict()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("OMDb", ["tvdb"]));
        var output = new RecordingOutput();

        var exitCode = await runner.InvokeAsync(
            [
                "match",
                "--path",
                directory.Path,
                "--media",
                "episode",
                "--id-imdb",
                "tt0133093"
            ],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
        output.Result!.EffectiveErrors.Should().ContainSingle()
            .Which.Should().Contain(
                "conflicts with the provider or ID domain");
    }

    [Fact]
    public async Task InvokeAsync_ExplicitDomainConflictAndUnsupportedMusic_AreRejectedBeforeExecution()
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", ["tvdb"]));

        var conflict = await runner.InvokeAsync(
            [
                "match",
                "--path",
                directory.Path,
                "--media",
                "movie",
                "--provider",
                "tvdb",
                "--provider-id",
                "42"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);
        var music = await runner.InvokeAsync(
            [
                "match",
                "--path",
                directory.Path,
                "--media",
                "music"
            ],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        conflict.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        music.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        executor.Request.Should().BeNull();
    }

    [Fact]
    public async Task InvokeAsync_UnicodePathWithTrailingSeparator_IsNotNormalizedInRequest()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"mediamatch_commands_カフェ_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var path = root + Path.DirectorySeparatorChar;
            var executor = new RecordingExecutor();
            var runner = new MediaMatchCommandLine(
                executor,
                Catalog("tmdb", episodeProviders: []));

            await runner.InvokeAsync(
                $"scan --path \"{path}\" --json",
                new RecordingOutput(),
                new RecordingInteraction(),
                root);

            ((ScanRequest)executor.Request!).Paths.Should().Equal(path);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Split_UncPathEndingInSeparator_PreservesSingleToken()
    {
        var tokens = MediaMatchCommandLine.Split(
            "scan --path \"\\\\library\\Media\\Show\\\"");

        tokens.Should().Equal(
            "scan",
            "--path",
            @"\\library\Media\Show\");
    }

    [Theory]
    [InlineData("--bogus-option", "Unrecognized option '--bogus-option'.")]
    [InlineData("--tmdb-id", "Use '--id-tmdb' instead.")]
    public async Task InvokeAsync_UnrecognizedOption_IsUsageError(
        string option,
        string expected)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["scan", directory.Path, option],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        output.Result!.Errors.Should().ContainSingle()
            .Which.Should().Contain(expected);
        executor.Request.Should().BeNull();
    }

    [Fact]
    public async Task InvokeAsync_EndOfOptions_AllowsDashPrefixedPath()
    {
        using var directory = TempDirectory.Create();
        var path = Path.Combine(directory.Path, "-library");
        Directory.CreateDirectory(path);
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["scan", "--", path],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().NotBeNull();
    }

    [Theory]
    [InlineData("--pattern")]
    [InlineData("--movie-format")]
    [InlineData("--episode-format")]
    public async Task InvokeAsync_MalformedRenameOption_IsUsageErrorBeforeExecution(
        string option)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var output = new RecordingOutput();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: []));

        var exitCode = await runner.InvokeAsync(
            ["rename", directory.Path, option, "{n", "--dry-run"],
            output,
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        output.Result!.Errors.Should().ContainSingle()
            .Which.Should().Contain("Invalid pattern").And.Contain("Unbalanced");
        executor.Request.Should().BeNull();
    }

    [Theory]
    [InlineData("--pattern", "-{n}")]
    [InlineData("--movie-format", "-{n}")]
    [InlineData("--episode-format", "-{n}")]
    [InlineData("--replace-after", "-=Release")]
    public async Task InvokeAsync_DashPrefixedOptionValue_IsAccepted(
        string option,
        string value)
    {
        using var directory = TempDirectory.Create();
        var executor = new RecordingExecutor();
        var runner = new MediaMatchCommandLine(
            executor,
            Catalog("tmdb", episodeProviders: ["tvdb"]));

        var exitCode = await runner.InvokeAsync(
            ["rename", directory.Path, option, value, "--dry-run"],
            new RecordingOutput(),
            new RecordingInteraction(),
            directory.Path);

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        executor.Request.Should().NotBeNull();
    }

    private static RegisteredDataSourceCatalog Catalog(
        string movie,
        IEnumerable<string> episodeProviders) =>
        new(
            [new MovieProvider(movie)],
            episodeProviders.Select(name => new EpisodeProvider(name)));

    private sealed class RecordingExecutor(bool reportProgress = false) : ICommandExecutor
    {
        public CommandRequest? Request { get; private set; }

        public CommandExecutionContext? Context { get; private set; }

        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            Context = context;
            if (reportProgress)
            {
                var writer = new CommandEventWriter(context);
                await writer.WriteMessageAsync("Starting", cancellationToken: cancellationToken);
                await writer.WriteProgressAsync("scan", 1, 1, cancellationToken: cancellationToken);
            }
            return CommandExecutionResult.Success(request.Command);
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

    private sealed class CancelledExecutor : ICommandExecutor
    {
        public Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default) =>
            Task.FromCanceled<CommandExecutionResult>(cancellationToken);
    }

    private sealed class FailingExecutor(Exception exception) : ICommandExecutor
    {
        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            await new CommandEventWriter(context).WriteMessageAsync(
                "Starting",
                cancellationToken: cancellationToken);
            throw exception;
        }
    }

    private sealed class RecordingLogger : ILogger<MediaMatchCommandLine>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    private sealed class MovieProvider(string name) : IMovieProvider, IProviderIdentity
    {
        public string Name => name;

        public string ProviderId => MediaProviderCatalog.Canonicalize(name);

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

    private sealed class EpisodeProvider(string name) : IEpisodeProvider, IProviderIdentity
    {
        public string Name => name;

        public string ProviderId => MediaProviderCatalog.Canonicalize(name);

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
