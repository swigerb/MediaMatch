using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.Services;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Caching.Memory;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Configuration;
using MediaMatch.Infrastructure.Http;
using Moq;

namespace MediaMatch.App.Tests.Services;

public sealed class ParityVectorsTests
{
    [Fact]
    public async Task NativeMatchNoCandidate_WritesCandidatesArrayNotNull()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_no_candidate_");
        var source = Path.Combine(root.FullName, "Dune.2021.mkv");
        await File.WriteAllBytesAsync(source, [0x4d, 0x45, 0x44, 0x49, 0x41]);

        try
        {
            var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
            settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AppSettings());

            var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
            analysis.Setup(service => service.AnalyzeAsync(
                    source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MediaAnalysisResult(
                    source,
                    MediaType.Movie,
                    1,
                    "Dune",
                    null,
                    null,
                    2021,
                    null,
                    null,
                    null));

            var pipeline = new Mock<IMatchingPipeline>(MockBehavior.Strict);
            pipeline.Setup(service => service.ProcessAsync(
                    source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(MatchResult.NoMatch(MediaType.Movie));

            var memoryCache = new MemoryCache(new MemoryCacheOptions());
            var executor = new ApplicationCommandExecutor(
                analysis.Object,
                pipeline.Object,
                settingsRepository.Object,
                Mock.Of<ILiveSettingsService>(),
                new MediaFileDiscovery(new MediaPathFilter()),
                new ProductionWorkflowSettings(new MediaDetector()),
                new MediaDetector(),
                Mock.Of<IRenamePreviewService>(),
                Mock.Of<IFileOrganizationService>(),
                new ReviewedPlanService(new ChecksumService()),
                new MetadataCache(memoryCache, persistentCacheDirectory: Path.Combine(root.FullName, "cache")),
                [],
                [],
                [],
                new MetadataRequestContext());

            var output = new CapturingConsoleOutput();
            var request = new MatchRequest(
                [source],
                Recursive: false,
                NoCache: false,
                Preset: null,
                Mask: null,
                IgnorePatterns: [],
                MediaType: null,
                ProviderSelection: null,
                Hits: 10,
                DetectOnly: false,
                Language: null,
                Output: new CommandOutputOptions(CommandOutputFormat.Json));
            var result = await executor.ExecuteAsync(
                request,
                new CommandExecutionContext(
                    Guid.NewGuid(),
                    root.FullName,
                    request.Output,
                    output,
                    new RejectingInteraction()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            result.Items.Should().NotBeNull();
            var candidates = result.Items!.Value
                .EnumerateArray()
                .Single()
                .GetProperty("candidates");
            candidates.ValueKind.Should().Be(JsonValueKind.Array);
            candidates.GetArrayLength().Should().Be(0);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    public static IEnumerable<object[]> Vectors()
    {
        yield return Vector("ParityVectors.Scan_Basic", ["scan", "--path", "{source}", "--format", "json"]);
        yield return Vector("ParityVectors.Scan_Recursive", ["scan", "--path", "{source}", "--recursive", "--mask", "*.mkv", "--ignore", "sample", "--no-cache", "--format", "json"]);
        yield return Vector("ParityVectors.Scan_MediaOverride", ["scan", "--path", "{source}", "--media", "movie", "--format", "json"]);
        yield return Vector("ParityVectors.Match_Hits", ["match", "--path", "{source}", "--hits", "3", "--format", "json"]);
        yield return Vector("ParityVectors.Match_LocalOnly", ["match", "--path", "{source}", "--local-only", "--format", "json"]);
        yield return Vector("ParityVectors.Match_Legacy", ["match", "--path", "{source}", "--legacy", "--format", "json"]);
        yield return Vector("ParityVectors.Match_DetectOnly", ["match", "--path", "{source}", "--detect-only", "--format", "json"]);
        yield return Vector("ParityVectors.Match_Language", ["match", "--path", "{source}", "--language", "fr", "--provider", "tmdb", "--provider-id", "438631", "--format", "json"]);
        yield return Vector("ParityVectors.Match_ImdbId", ["match", "--path", "{source}", "--id-imdb", "tt0133093", "--format", "json"]);
        yield return Vector("ParityVectors.Match_TmdbId", ["match", "--path", "{source}", "--id-tmdb", "438631", "--format", "json"]);
        yield return Vector("ParityVectors.Match_TvmazeId", ["match", "--path", "{source}", "--id-tvmaze", "82", "--format", "json"]);
        yield return Vector("ParityVectors.Match_TvdbId", ["match", "--path", "{source}", "--id-tvdb", "81189", "--format", "json"]);
        yield return Vector("ParityVectors.Match_Candidate", ["match", "--path", "{source}", "--provider", "tmdb", "--candidate", "1", "--format", "json"]);
        yield return Vector("ParityVectors.Match_MovieApi", ["match", "--path", "{source}", "--movie-api", "tmdb", "--format", "json"]);
        yield return Vector("ParityVectors.Match_EpisodeApi", ["match", "--path", "{source}", "--episode-api", "tvmaze", "--format", "json"]);
        yield return Vector("ParityVectors.Rename_Media_Override_Movie", ["rename", "--path", "{source}", "--media", "movie", "--movie-format", "MOVIE-{n}-{y}{extension}", "--movie-directory", "{root}/movies", "--dry-run", "--format", "json"]);
        yield return Vector("ParityVectors.Rename_Media_Override_Episode", ["rename", "--path", "{source}", "--media", "episode", "--episode-format", "SERIES/{n}/S{s00}E{e00}-{t}{extension}", "--episode-directory", "{root}/series", "--dry-run", "--format", "json"]);
        yield return Vector("ParityVectors.Rename_Lower_Scene", ["rename", "--path", "{source}", "--lower", "--scene", "--replace-after", "The=Release", "--dry-run", "--format", "json"]);
        yield return Vector("ParityVectors.Rename_ReplaceBefore", ["rename", "--path", "{source}", "--replace-before", "Bad.S01E01=Movie", "--dry-run", "--format", "json"]);
        yield return Vector("ParityVectors.Rename_Language_Hits", ["rename", "--path", "{source}", "--language", "fr", "--hits", "5", "--dry-run", "--format", "json"]);
        yield return Vector("ParityVectors.Rename_SavePlan", ["rename", "--path", "{source}", "--save-plan", "{root}/plan.json", "--format", "json"]);
        yield return Vector("ParityVectors.Rename_ActionTest", ["rename", "--path", "{source}", "--action", "test", "--no-guess", "--format", "json"]);
        yield return Vector("ParityVectors.Subtitle", ["subtitle", "--path", "{source}", "--language", "en", "--format", "json"]);
        yield return Vector("ParityVectors.CacheClear", ["cache", "clear", "--format", "json"]);
        yield return Vector("ParityVectors.CacheStatus", ["cache", "status", "--json"]);
        yield return Vector("ParityVectors.ConfigDump", ["--config-dump", "--format", "json"]);
        yield return Vector("ParityVectors.ConfigGet", ["config", "get", "tmdb_api_key", "--reveal", "--format", "json"]);
        yield return Vector("ParityVectors.ConfigList", ["config", "list", "--format", "json"]);
        yield return Vector("ParityVectors.ConfigCheck", ["config", "check", "--format", "json"]);
        yield return Vector("ParityVectors.ConfigSet", ["config", "set", "language", "fr", "--format", "json"]);
        yield return Vector("ParityVectors.ConfigIgnore", ["scan", "--path", "{source}", "--config-ignore", "--format", "json"]);
        yield return Vector("ParityVectors.ConfigPath", ["scan", "--path", "{source}", "--config-path", "{root}/mediamatch.json", "--format", "json"]);
        yield return Vector("ParityVectors.OutputCommonOptions", ["scan", "--path", "{source}", "--batch", "--no-style", "--quiet", "--verbose", "--format", "json"]);
        yield return Vector("ParityVectors.UndoList", ["undo", "--list", "--format", "json"]);

        yield return Vector("ParityVectors.Rejected_LocalOnlyProvider", ["match", "--path", "{source}", "--local-only", "--provider", "tmdb", "--provider-id", "438631", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_LegacyProvider", ["match", "--path", "{source}", "--legacy", "--provider", "tmdb", "--provider-id", "438631", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_DetectOnlyProvider", ["match", "--path", "{source}", "--detect-only", "--provider", "tmdb", "--provider-id", "438631", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_MatchSavePlan", ["match", "--path", "{source}", "--save-plan", "{root}/plan.json", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_MatchPlan", ["match", "--path", "{source}", "--plan", "{root}/plan.json", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_RenameHitsZero", ["rename", "--path", "{source}", "--hits", "0", "--dry-run", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_NoGuessUnselected", ["rename", "--path", "{source}", "--no-guess", "--dry-run=false", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_UnknownProvider", ["match", "--path", "{source}", "--provider", "not-registered", "--provider-id", "1", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_ConfigIgnoreWithPath", ["scan", "--path", "{source}", "--config-ignore", "--config-path", "{root}/mediamatch.json", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_InvalidFormat", ["scan", "--path", "{source}", "--format", "xml"], 2);
        yield return Vector("ParityVectors.Rejected_UndoMissingTarget", ["undo", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_UndoListYes", ["undo", "--list", "--yes", "--format", "json"], 2);
        yield return Vector("ParityVectors.Rejected_UndoMultipleTargets", ["undo", "--last", "--list", "--format", "json"], 2);
        yield return Vector("ParityVectors.NativeOnly_PostApply", ["rename", "--path", "{source}", "--apply", "thumbnail", "--dry-run", "--format", "json"], 2, nativeOnly: true);
        yield return Vector("ParityVectors.NativeOnly_UnreviewedApply", ["rename", "--path", "{source}", "--format", "json"], 2, nativeOnly: true);
    }

    private static object[] Vector(
        string name,
        string[] argv,
        int expectedExit = 0,
        bool nativeOnly = false) =>
        [name, argv, expectedExit, nativeOnly];

    [Theory]
    [MemberData(nameof(Vectors))]
    public async Task ParityVectors_CliAndNativeProduceSameRequestExitAndEnvelope(
        string name,
        string[] templateArguments,
        int expectedExit,
        bool nativeOnly)
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_parity_vectors_");
        var source = Path.Combine(directory.FullName, "The.Movie.2020.mkv");
        await File.WriteAllBytesAsync(source, [0x4d, 0x45, 0x44, 0x49, 0x41]);
        var configPath = Path.Combine(directory.FullName, "mediamatch.json");
        if (!File.Exists(configPath))
        {
            await File.WriteAllTextAsync(configPath, "{}");
        }
        try
        {
            var arguments = templateArguments
                .Select(argument => argument
                    .Replace("{source}", source)
                    .Replace("{root}", directory.FullName))
                .ToArray();

            var cliExecutor = new CapturingExecutor(expectedExit);
            var cliCatalog = CreateCatalog(out var movieProviders, out var episodeProviders);
            var cli = new MediaMatchCommandLine(cliExecutor, cliCatalog);
            var cliOutput = new CapturingConsoleOutput();
            var cliExit = await cli.InvokeAsync(
                arguments,
                cliOutput,
                new RejectingInteraction(),
                directory.FullName);

            var settings = new AppSettings();
            var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
            settingsRepository
                .Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(settings);
            settingsRepository
                .Setup(repository => repository.SaveAsync(
                    It.IsAny<AppSettings>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            settingsRepository
                .Setup(repository => repository.UpdateAsync(
                    It.IsAny<Action<AppSettings>>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var liveSettings = new Mock<ILiveSettingsService>(MockBehavior.Strict);
            liveSettings
                .Setup(service => service.ApplySavedAsync(It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
            analysis
                .Setup(service => service.AnalyzeAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((string file, CancellationToken _) => new MediaAnalysisResult(
                    file,
                    MediaType.Movie,
                    1,
                    "The Movie",
                    null,
                    null,
                    2020,
                    null,
                    null,
                    null));

            var matchingPipeline = new MatchingPipeline(
                episodeProviders,
                movieProviders);

            var preview = new RenamePreviewService(
                matchingPipeline,
                new ScribanExpressionEngine());
            var subtitleProvider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
            subtitleProvider.SetupGet(provider => provider.Name).Returns("Synthetic");
            subtitleProvider.SetupGet(provider => provider.IsAvailable).Returns(true);
            subtitleProvider
                .Setup(provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<SubtitleDescriptor>());
            var memoryCache = new MemoryCache(new MemoryCacheOptions());
            var metadataCache = new MetadataCache(
                memoryCache,
                persistentCacheDirectory: Path.Combine(directory.FullName, "cache"));
            var undoService = new Mock<IUndoService>();
            undoService.Setup(service => service.GetJournalAsync())
                .ReturnsAsync(Array.Empty<UndoEntry>());
            var nativeExecutor = new ApplicationCommandExecutor(
                analysis.Object,
                matchingPipeline,
                settingsRepository.Object,
                liveSettings.Object,
                new MediaFileDiscovery(new MediaPathFilter()),
                new ProductionWorkflowSettings(new MediaDetector()),
                new MediaDetector(),
                preview,
                Mock.Of<IFileOrganizationService>(),
                new ReviewedPlanService(new ChecksumService()),
                metadataCache,
                movieProviders,
                episodeProviders,
                [subtitleProvider.Object],
                new MetadataRequestContext(),
                undoService: undoService.Object);

            var capturingNativeExecutor = new DelegatingCapturingExecutor(nativeExecutor);
            var nativeLine = string.Join(" ", arguments.Select(QuoteArgument));
            var nativeCatalog = CreateCatalog(out _, out _);
            var native = new MediaMatchCommandLine(capturingNativeExecutor, nativeCatalog);
            var nativeOutput = new CapturingConsoleOutput();
            var nativeExit = await native.InvokeAsync(
                nativeLine,
                nativeOutput,
                new RejectingInteraction(),
                directory.FullName);

            if (nativeOnly)
            {
                nativeExit.Should().Be(expectedExit, $"{name} is a documented native-only difference");
                return;
            }

            cliExit.Should().Be(expectedExit, $"{name} CLI exit");
            nativeExit.Should().Be(expectedExit, $"{name} native exit");
            cliExit.Should().Be(nativeExit, $"{name} exit parity");

            if (expectedExit == 0)
            {
                cliExecutor.Request.Should().NotBeNull($"{name} CLI request");
                capturingNativeExecutor.Request.Should().NotBeNull($"{name} native request");
                NormalizeRequest(cliExecutor.Request!).Should().Be(
                    NormalizeRequest(capturingNativeExecutor.Request!),
                    $"{name} request parity");
            }

            NormalizeEnvelope(cliOutput, cliExit).Should().Be(
                NormalizeEnvelope(nativeOutput, nativeExit),
                $"{name} JSON envelope parity");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string QuoteArgument(string argument)
    {
        if (argument.IndexOfAny([' ', '"']) < 0)
            return argument;
        return "\"" + argument.Replace("\"", "\\\"") + "\"";
    }

    private static string NormalizeRequest(CommandRequest request)
    {
        var shape = request switch
        {
            ScanRequest scan => "scan|" + scan.Paths.Count + "|" + scan.Recursive + "|" +
                scan.NoCache + "|" + scan.MediaType,
            MatchRequest match => "match|" + match.Paths.Count + "|" + match.Recursive + "|" +
                match.NoCache + "|" + match.MediaType + "|" + match.Hits + "|" + match.DetectOnly,
            RenameRequest rename => "rename|" + rename.Paths.Count + "|" + rename.MediaType + "|" +
                rename.DryRun + "|" + rename.Action + "|" + (rename.PostActions ?? "") + "|" +
                rename.SavePlanPath?.EndsWith("plan.json", StringComparison.OrdinalIgnoreCase) + "|" +
                rename.PlanPath,
            SubtitleRequest subtitle => "subtitle|" + subtitle.Path + "|" + subtitle.Language,
            CacheClearRequest => "cache-clear",
            CacheStatusRequest => "cache-status",
            ConfigSetRequest set => "config-set|" + set.Key,
            ConfigGetRequest get => "config-get|" + get.Key + "|" + get.Reveal,
            ConfigListRequest list => "config-list|" + list.Reveal,
            ConfigCheckRequest => "config-check",
            ConfigDumpRequest dump => "config-dump|" + dump.Reveal,
            ConfigRecoveryShowRequest recovery => "config-recovery|" + recovery.Reveal,
            UndoRequest undo => "undo|" + undo.SessionId + "|" + undo.List + "|" +
                undo.Last + "|" + undo.Confirmed,
            _ => request.GetType().Name
        };
        return request.Command + "|" + shape + "|all=" + request.ExplicitOptions.All;
    }

    private static string NormalizeEnvelope(
        CapturingConsoleOutput output,
        int exitCode)
    {
        var result = output.Events.OfType<CommandResultEvent>().LastOrDefault()?.Result;
        var envelope = new
        {
            command = result?.Command,
            status = result?.Status ?? (exitCode == 0 ? "success" : "error"),
            exitCode = result?.ExitCode ?? exitCode,
            errors = result?.EffectiveErrors
                .Select(error => Redact(error))
                .ToArray() ?? [],
            itemsPresent = result?.Items is not null,
            message = result is null
                ? null
                : result.Status == "success"
                    ? null
                    : "normalized-error"
        };
        return JsonSerializer.Serialize(envelope);
    }

    private static string Redact(string text)
    {
        var normalized = text
            .Replace("\\", "/")
            .Replace(Path.GetTempPath().Replace("\\", "/"), "{temp}/");
        return SensitiveDataRedactor.RedactText(normalized);
    }

    private static RegisteredDataSourceCatalog CreateCatalog(
        out IReadOnlyList<IMovieProvider> movieProviders,
        out IReadOnlyList<IEpisodeProvider> episodeProviders)
    {
        var tmdb = new Mock<IMovieProvider>(MockBehavior.Strict);
        tmdb.SetupGet(provider => provider.Name).Returns("TMDb");
        tmdb.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId).Returns("tmdb");
        tmdb.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Movie", 2020, TmdbId: 438631)]);
        tmdb.Setup(provider => provider.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie movie, CancellationToken _) => new MovieInfo(
                movie.Name,
                movie.Year,
                TmdbId: movie.TmdbId,
                ImdbId: "tt0133093",
                Overview: null,
                Tagline: null,
                PosterUrl: null,
                Rating: null,
                Runtime: null,
                Certification: null,
                Genres: [],
                Cast: [],
                Crew: []));
        var omdb = new Mock<IMovieProvider>(MockBehavior.Strict);
        omdb.SetupGet(provider => provider.Name).Returns("OMDb");
        omdb.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId).Returns("omdb");
        var imdbMovie = new Movie("The Movie", 2020, ProviderId: "tt0133093");
        omdb.As<IProviderStringIdMovieProvider>()
            .Setup(resolver => resolver.TryCreateMovieFromId(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                "tt0133093",
                out imdbMovie))
            .Returns(true);
        omdb.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Movie", 2020, TmdbId: 438631)]);
        omdb.Setup(provider => provider.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie movie, CancellationToken _) => new MovieInfo(
                movie.Name,
                movie.Year,
                TmdbId: movie.TmdbId,
                ImdbId: "tt0133093",
                Overview: null,
                Tagline: null,
                PosterUrl: null,
                Rating: null,
                Runtime: null,
                Certification: null,
                Genres: [],
                Cast: [],
                Crew: []));
        var tvmaze = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        tvmaze.SetupGet(provider => provider.Name).Returns("TVMaze");
        tvmaze.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId).Returns("tvmaze");
        tvmaze.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("The Series", 82)]);
        tvmaze.Setup(provider => provider.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("The Series", 1, 1, "Pilot")]);
        tvmaze.Setup(provider => provider.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo("The Series", "82", null, null, null, null, null, []));
        var tvdb = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        tvdb.SetupGet(provider => provider.Name).Returns("TVDb");
        tvdb.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId).Returns("tvdb");
        tvdb.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("The Series", 81189)]);
        tvdb.Setup(provider => provider.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("The Series", 1, 1, "Pilot")]);
        tvdb.Setup(provider => provider.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo("The Series", "81189", null, null, null, null, null, []));

        movieProviders = [tmdb.Object, omdb.Object];
        episodeProviders = [tvmaze.Object, tvdb.Object];
        return new RegisteredDataSourceCatalog(movieProviders, episodeProviders);
    }

    private sealed class CapturingExecutor(int expectedExit) : ICommandExecutor
    {
        public CommandRequest? Request { get; private set; }

        public Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            var result = expectedExit == 0
                ? CommandExecutionResult.SuccessWithItems(
                    request.Command,
                    new { command = request.Command })
                : CommandExecutionResult.Failure(
                    request.Command,
                    "normalized rejected combination",
                    expectedExit);
            return Task.FromResult(result);
        }
    }

    private sealed class DelegatingCapturingExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public CommandRequest? Request { get; private set; }

        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return await inner.ExecuteAsync(request, context, cancellationToken);
        }
    }

    private sealed class CapturingConsoleOutput : IConsoleOutput
    {
        public List<CommandOutputEvent> Events { get; } = [];

        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(outputEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RejectingInteraction : ICommandInteraction
    {
        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Confirmation was not expected.");

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Selection was not expected.");
    }
}
