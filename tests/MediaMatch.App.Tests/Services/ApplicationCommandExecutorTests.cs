using System.Net;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Metadata;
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
using MediaMatch.Infrastructure.Providers;
using Moq;

namespace MediaMatch.App.Tests.Services;

public sealed class ApplicationCommandExecutorTests
{
    private static void SetProviderId<T>(Mock<T> provider, string providerId)
        where T : class =>
        provider.As<IProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns(providerId);

    [Theory]
    [InlineData("movie", "Breaking.Bad.S01E01.1080p.mkv", "<movie><title>Movie 2020</title><year>2020</year></movie>", "MOVIE-Movie 2020-2020.mkv")]
    [InlineData("episode", "The.Movie.2020.mkv", "<episodedetails><showtitle>Series Override</showtitle><season>1</season><episode>1</episode><title>Pilot</title></episodedetails>", "SERIES-Series Override-S01E01-Pilot.mkv")]
    public async Task InvokeAsync_MediaOverrideWithLocalNfo_UsesNativeParserExecutorAndRealPreview(
        string mediaOverride,
        string sourceName,
        string nfoContents,
        string expectedFileName)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_real_nfo_");
        var movieRoot = Path.Combine(root.FullName, "MOVIES");
        var seriesRoot = Path.Combine(root.FullName, "SERIES");
        var source = Path.Combine(root.FullName, sourceName);
        await File.WriteAllBytesAsync(source, [0x4d, 0x45, 0x44, 0x49, 0x41]);
        var nfoPath = Path.ChangeExtension(source, ".nfo");
        await File.WriteAllTextAsync(nfoPath, nfoContents);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var nfoBytes = await File.ReadAllBytesAsync(nfoPath);
        var nfo = new NfoMetadataProvider();
        var movieProvider = mediaOverride == "movie"
            ? new Mock<IMovieProvider>(MockBehavior.Strict).Object
            : nfo;
        var episodeProvider = mediaOverride == "episode"
            ? new Mock<IEpisodeProvider>(MockBehavior.Strict).Object
            : nfo;
        var pipeline = new MatchingPipeline(
            [mediaOverride == "episode" ? nfo : episodeProvider],
            [mediaOverride == "movie" ? nfo : movieProvider]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var settings = new AppSettings
        {
            RenamePatterns = new RenameSettings
            {
                MoviePattern = "MOVIE-{n}-{y}{extension}",
                SeriesPattern = "SERIES-{n}-S{s00}E{e00}-{t}{extension}"
            },
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = movieRoot,
                SeriesRoot = seriesRoot
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext());
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [nfo],
                [nfo]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "rename",
                    "--path",
                    source,
                    "--media",
                    mediaOverride,
                    "--replace-before",
                    "Bad.S01E01=Movie",
                    "--dry-run",
                    "--json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            var diffs = output.Events.OfType<CommandDiffEvent>().ToArray();
            diffs.Should().HaveCount(2);
            var primary = diffs.Single(diff => diff.OriginalPath == source);
            var companion = diffs.Single(diff => diff.OriginalPath == nfoPath);
            primary.NewPath.Should().EndWith(expectedFileName);
            primary.NewPath.Should().StartWith(
                mediaOverride == "movie"
                    ? movieRoot + Path.DirectorySeparatorChar
                    : seriesRoot + Path.DirectorySeparatorChar);
            companion.NewPath.Should().Be(Path.ChangeExtension(primary.NewPath, ".nfo"));
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
            (await File.ReadAllBytesAsync(nfoPath)).Should().Equal(nfoBytes);
            Directory.Exists(movieRoot).Should().BeFalse();
            Directory.Exists(seriesRoot).Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("movie", "Breaking.Bad.S01E01.1080p.mkv", "SERIES-{n}-{s00e00}-{t}{extension}", "MOVIE-Movie Override-2020.mkv")]
    [InlineData("episode", "The.Movie.2020.mkv", "SERIES/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}", "SERIES\\Series Override\\Season 01\\Series Override - S01E01 - Pilot.mkv")]
    public async Task InvokeAsync_MediaOverride_UsesResolvedMediaPatternAndRootThroughNativeParser(
        string mediaOverride,
        string sourceName,
        string episodePattern,
        string expectedRelativePath)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_media_override_");
        var movieRoot = Path.Combine(root.FullName, "DISTINCT-MOVIE-ROOT");
        var seriesRoot = Path.Combine(root.FullName, "DISTINCT-SERIES-ROOT");
        var source = Path.Combine(root.FullName, sourceName);
        await File.WriteAllBytesAsync(source, [0x4d, 0x45, 0x44, 0x49, 0x41]);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var settings = new AppSettings
        {
            RenamePatterns = new RenameSettings
            {
                MoviePattern = "MOVIE-{n}-{y}{extension}",
                SeriesPattern = episodePattern
            },
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = movieRoot,
                SeriesRoot = seriesRoot
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var pipeline = new Mock<IMatchingPipeline>();
        pipeline.Setup(service => service.ProcessAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string file, CancellationToken _) =>
                mediaOverride == "movie"
                    ? new MatchResult(
                        MediaType.Movie,
                        1,
                        "synthetic",
                        Movie: new Movie("Movie Override", 2020))
                    : new MatchResult(
                        MediaType.TvSeries,
                        1,
                        "synthetic",
                        Episode: new Episode("Series Override", 1, 1, "Pilot"),
                        SeriesInfo: new SeriesInfo(
                            "Series Override", "1", null, null, null, null, null, [])));
        var preview = new RenamePreviewService(
            pipeline.Object,
            new ScribanExpressionEngine());
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            metadataRequestContext: new MetadataRequestContext());
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                Array.Empty<IMovieProvider>(),
                Array.Empty<IEpisodeProvider>()));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "rename",
                    "--path",
                    source,
                    "--media",
                    mediaOverride,
                    "--dry-run",
                    "--json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            var diff = output.Events.OfType<CommandDiffEvent>().Should().ContainSingle().Which;
            var expectedRoot = mediaOverride == "movie" ? movieRoot : seriesRoot;
            var expectedPath = Path.Combine(expectedRoot, expectedRelativePath);
            diff.NewPath.Should().Be(expectedPath);
            diff.NewPath.Should().StartWith(expectedRoot + Path.DirectorySeparatorChar);
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
            Directory.Exists(movieRoot).Should().BeFalse();
            Directory.Exists(seriesRoot).Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("movie", "--movie-directory", "Conflict.Movie.2020.mkv")]
    [InlineData("episode", "--episode-directory", "Conflict.Show.S01E02.mkv")]
    public async Task InvokeAsync_ExplicitMediaDirectoryPrecedesInPlacePreset(
        string mediaOverride,
        string directoryOption,
        string sourceName)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_preset_output_");
        var outputRoot = Path.Combine(root.FullName, "AUTHORIZED");
        var source = Path.Combine(root.FullName, sourceName);
        await File.WriteAllTextAsync(source, "media");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(source, ".nfo"),
            mediaOverride == "movie"
                ? "<movie><title>Conflict Movie</title><year>2020</year></movie>"
                : "<episodedetails><showtitle>Conflict Show</showtitle><season>1</season><episode>2</episode><title>Second</title></episodedetails>");
        var nfo = new NfoMetadataProvider();
        var pipeline = new MatchingPipeline([nfo], [nfo]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var appSettings = new AppSettings
        {
            PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion,
            Presets =
            [
                new PresetDefinitionSettings
                {
                    Name = "Simple In-Place",
                    InPlace = true
                }
            ]
        };
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(appSettings);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext());
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog([nfo], [nfo]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "rename",
                    "--path",
                    source,
                    "--media",
                    mediaOverride,
                    "--dry-run",
                    "--preset",
                    "Simple In-Place",
                    directoryOption,
                    outputRoot,
                    "--json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            var diffs = output.Events.OfType<CommandDiffEvent>().ToArray();
            diffs.Should().NotBeEmpty();
            diffs.Should().OnlyContain(diff =>
                diff.NewPath!.StartsWith(
                    outputRoot + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase));
            Directory.Exists(outputRoot).Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ConfigIgnorePreviewExceptionOrCancellation_DisposesInstrumentedScope(
        bool cancelAfterPreviewEntry)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_config_scope_");
        var source = Path.Combine(root.FullName, "scope.mkv");
        await File.WriteAllBytesAsync(source, [0x73, 0x63, 0x6f, 0x70, 0x65]);
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var realContext = new MetadataRequestContext();
        var previous = new AppSettings();
        previous.ApiKeys.TmdbApiKey = "previous";
        using var previousScope = realContext.BeginSettings(previous);
        var context = new InstrumentedInvocationContext(realContext);
        var live = new LiveProviderConfiguration(
            new ApiConfiguration(),
            previous,
            context);
        var previewEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewNever = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        preview.Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<RenameAction>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (
                IReadOnlyList<string> files,
                string pattern,
                string destinationRoot,
                RenameAction action,
                CancellationToken cancellationToken) =>
            {
                context.Settings!.ApiKeys.TmdbApiKey.Should().BeEmpty();
                live.Current.Api.TmdbApiKey.Should().BeEmpty();
                previewEntered.SetResult();
                await previewNever.Task.WaitAsync(cancellationToken);
                throw new InvalidOperationException("synthetic preview failure");
            });
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview.Object,
            metadataRequestContext: context);
        using var cancellation = new CancellationTokenSource();
        var options = new CommandOutputOptions(IgnoreConfiguration: true);

        try
        {
            var invocation = executor.ExecuteAsync(
                new RenameRequest(
                    Paths: [source],
                    Pattern: null,
                    MovieFormat: null,
                    EpisodeFormat: null,
                    OutputRoot: root.FullName,
                    MovieOutputRoot: null,
                    EpisodeOutputRoot: null,
                    DryRun: true,
                    Recursive: false,
                    NoCache: false,
                    Preset: null,
                    Mask: null,
                    IgnorePatterns: [],
                    MediaType: null,
                    Action: RenameAction.Move,
                    PostActions: null,
                    SavePlanPath: null,
                    PlanPath: null,
                    Confirmed: false,
                    NoGuess: false,
                    NoOverwrite: true,
                    Lowercase: false,
                    Scene: false,
                    Language: null,
                    ReplacementsBefore: [],
                    ReplacementsAfter: [],
                    ProviderSelection: null,
                    Hits: 10,
                    HitsSpecified: false,
                    Output: options),
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: options),
                cancellation.Token);

            await previewEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            if (cancelAfterPreviewEntry)
            {
                cancellation.Cancel();
                Func<Task> cancelledAction = async () => await invocation;
                await cancelledAction.Should().ThrowAsync<OperationCanceledException>();
            }
            else
            {
                previewNever.SetResult();
                var result = await invocation;
                result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
            }

            context.Settings.Should().BeSameAs(previous);
            live.Current.Api.TmdbApiKey.Should().Be("previous");
            context.BeginCount.Should().Be(1);
            context.DisposeCount.Should().Be(1);
            settings.VerifyNoOtherCalls();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_DetectOnlyWithLanguageAndQuiet_UsesDetectionScopeWithoutLookup()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_detect_only_");
        var file = Path.Combine(root.FullName, "Sample.2026.mkv");
        await File.WriteAllTextAsync(file, "media");
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var pipeline = new Mock<IMatchingPipeline>();
        var analysis = new Mock<IMediaAnalysisService>();
        analysis.Setup(service => service.AnalyzeAsync(file, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                file,
                MediaType.Movie,
                1,
                "Sample",
                null,
                null,
                2026,
                null,
                null,
                null));
        var requestContext = new Mock<IMetadataRequestContext>();
        requestContext.Setup(context => context.BeginLanguage("fr"))
            .Returns(Mock.Of<IDisposable>());
        var output = new RecordingConsoleOutput();
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            analysisService: analysis.Object,
            matchingPipeline: pipeline.Object,
            metadataRequestContext: requestContext.Object);

        try
        {
            var result = await executor.ExecuteAsync(
                new MatchRequest(
                    [file],
                    Recursive: false,
                    NoCache: false,
                    Preset: null,
                    Mask: null,
                    IgnorePatterns: [],
                    MediaType: null,
                    ProviderSelection: null,
                    Hits: 10,
                    DetectOnly: true,
                    Language: "fr",
                    Output: new CommandOutputOptions(Quiet: true)),
                CreateContext(
                    root.FullName,
                    output,
                    outputOptions: new CommandOutputOptions(Quiet: true)));

            result.ExitCode.Should().Be(
                MediaMatchExitCodes.Success,
                $"{result.Status}: {result.Message}; {string.Join("; ", result.EffectiveErrors)}; {string.Join("; ", output.Events.Select(@event => @event.ToString()))}");
            pipeline.Verify(
                service => service.ProcessAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            requestContext.Verify(context => context.BeginLanguage("fr"), Times.Once);
            output.Events.Should().NotContain(@event => @event is CommandProgressEvent);
            result.Items!.Value.GetArrayLength().Should().Be(1);
            result.Items.Value[0].GetProperty("isMatch").GetBoolean().Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_LocalOnlyProviderSelection_ReturnsSpecificUsageError()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_local_only_");
        var executor = CreateExecutor(
            Mock.Of<ISettingsRepository>(),
            Mock.Of<IFileOrganizationService>());
        var request = new MatchRequest(
            [Path.Combine(root.FullName, "Sample.2026.mkv")],
            Recursive: false,
            NoCache: false,
            Preset: null,
            Mask: null,
            IgnorePatterns: [],
            MediaType: null,
            ProviderSelection: new ProviderSelectionOptions(
                Provider: "tmdb",
                MovieProvider: null,
                EpisodeProvider: null,
                ProviderId: "438631",
                ImdbId: null,
                TmdbId: null,
                TvdbId: null,
                TvmazeId: null,
                CandidateIndex: null),
            Hits: 10,
            DetectOnly: true,
            Language: null,
            Output: new CommandOutputOptions(CommandOutputFormat.Json));

        try
        {
            var result = await executor.ExecuteAsync(
                request,
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: request.Output));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.EffectiveErrors.Should().Equal(
                "--local-only, --legacy, and --detect-only cannot be combined with provider selection.");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_UndoPreviewAndApply_UseInjectedTemporaryJournal()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_undo_");
        var journalPath = Path.Combine(root.FullName, "undo.json");
        var original = Path.Combine(root.FullName, "Original.mkv");
        var destination = Path.Combine(root.FullName, "Renamed.mkv");
        await File.WriteAllTextAsync(original, "media");
        File.Move(original, destination);
        var sessionId = Guid.NewGuid();
        var undo = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        await undo.RecordAsync(
            [
                new UndoEntry(
                    original,
                    destination,
                    DateTimeOffset.UtcNow,
                    MediaType.Movie,
                    SessionId: sessionId)
            ],
            sessionId);
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var audit = new RenameAuditLog(root.FullName);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            undoService: undo,
            auditLog: audit);
        var previewRequest = new UndoRequest(
            sessionId,
            Last: false,
            List: false,
            Confirmed: false,
            new CommandOutputOptions(CommandOutputFormat.Json));

        try
        {
            var preview = await executor.ExecuteAsync(
                previewRequest,
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: previewRequest.Output));

            preview.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            preview.Items!.Value.EnumerateArray().Single()
                .GetProperty("preview").GetBoolean().Should().BeTrue();
            File.Exists(audit.FilePath).Should().BeFalse();
            var history = await executor.ExecuteAsync(
                new HistoryListRequest(null, previewRequest.Output),
                CreateContext(root.FullName, new RecordingConsoleOutput(), outputOptions: previewRequest.Output));
            history.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            history.Items!.Value.GetArrayLength().Should().Be(1);
            File.Exists(original).Should().BeFalse();
            File.Exists(destination).Should().BeTrue();

            var applyRequest = previewRequest with { Confirmed = true };
            var applied = await executor.ExecuteAsync(
                applyRequest,
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: applyRequest.Output));

            applied.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            applied.Items!.Value.EnumerateArray().Single()
                .GetProperty("succeeded").GetBoolean().Should().BeTrue();
            File.Exists(original).Should().BeTrue();
            File.Exists(destination).Should().BeFalse();
            var record = JsonSerializer.Deserialize<JsonElement>((await File.ReadAllLinesAsync(audit.FilePath)).Single());
            record.GetProperty("host").GetString().Should().Be("console");
            record.GetProperty("batchId").GetGuid().Should().Be(sessionId);
            record.GetProperty("event").GetString().Should().Be("undo");
            record.GetProperty("items")[0].GetProperty("result").GetString().Should().Be("undone");
        }
        finally
        {
            undo.Dispose();
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    public async Task ExecuteAsync_PinnedConfiguredTvMazeOrganicMiss_IsSuccessWithoutFailures(
        string command)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_tvmaze_miss_");
        var file = Path.Combine(root.FullName, "Example.Show.S01E02.mkv");
        await File.WriteAllTextAsync(file, "synthetic");

        var unified = new Mock<IMediaMetadataProvider>();
        unified.SetupGet(provider => provider.Id).Returns("tvmaze");
        unified.SetupGet(provider => provider.DisplayName).Returns("TVmaze");
        unified.SetupGet(provider => provider.SupportedKinds)
            .Returns(MediaKinds.TvEpisode);
        unified.SetupGet(provider => provider.AuthMode)
            .Returns(ProviderAuthMode.Keyless);
        unified.SetupGet(provider => provider.IsConfigured).Returns(true);
        unified.Setup(provider => provider.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        unified.Setup(provider => provider.GetEpisodesAsync(
                It.IsAny<MediaCandidate>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var episodeAdapter = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeAdapter.SetupGet(provider => provider.Name).Returns("TVmaze");
        episodeAdapter.As<IProviderIdentity>()
            .SetupGet(provider => provider.ProviderId).Returns("tvmaze");
        episodeAdapter.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured).Returns(true);

        var scope = new Mock<IProviderFailureScope>();
        scope.Setup(candidate => candidate.Failures).Returns([]);
        var diagnostics = new Mock<IProviderFailureDiagnostics>();
        diagnostics.Setup(candidate => candidate.BeginScope()).Returns(scope.Object);
        var registry = new MediaProviderRegistry([unified.Object]);
        var resolver = new TieredMetadataResolver(
            registry,
            Mock.Of<IResolvedIdentityCache>(),
            [],
            failureDiagnostics: diagnostics.Object);
        var pipeline = new MatchingPipeline(
            [episodeAdapter.Object],
            [],
            providerRegistry: registry,
            tieredResolver: resolver);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(candidate => candidate.AnalyzeAsync(
                file,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                file,
                MediaType.TvSeries,
                1,
                "Example Show",
                1,
                2,
                null,
                null,
                null,
                null));
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            analysisService: analysis.Object,
            matchingPipeline: pipeline,
            episodeProviders: [episodeAdapter.Object],
            providerFailureDiagnostics: diagnostics.Object);
        var providerSelection = new ProviderSelectionOptions(
            Provider: null,
            MovieProvider: null,
            EpisodeProvider: "tvmaze",
            ProviderId: null,
            ImdbId: null,
            TmdbId: null,
            TvdbId: null,
            TvmazeId: null,
            CandidateIndex: null);
        var output = new RecordingConsoleOutput();

        try
        {
            CommandExecutionResult result;
            if (command == "match")
            {
                result = await executor.ExecuteAsync(
                    new MatchRequest(
                        [file],
                        Recursive: false,
                        NoCache: true,
                        Preset: null,
                        Mask: null,
                        IgnorePatterns: [],
                        MediaType: "episode",
                        ProviderSelection: providerSelection,
                        Hits: 10,
                        DetectOnly: false,
                        Language: null,
                        Output: new CommandOutputOptions()),
                    CreateContext(root.FullName, output));
            }
            else
            {
                result = await executor.ExecuteAsync(
                    RenameRequestWith(dryRun: true) with
                    {
                        Paths = [file],
                        OutputRoot = root.FullName,
                        ProviderSelection = providerSelection
                    },
                    CreateContext(root.FullName, output));
            }

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            diagnostics.Verify(
                candidate => candidate.Record(It.IsAny<ProviderFailure>()),
                Times.Never);
            unified.Verify(
                provider => provider.SearchAsync(
                    It.Is<MediaSearchQuery>(query => query.Kind == MediaKinds.TvEpisode),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            episodeAdapter.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("TMDb", HttpStatusCode.Unauthorized, "tmdb_api_key",
        "TMDb rejected the configured API key (HTTP 401). Update tmdb_api_key.")]
    [InlineData("OMDb", HttpStatusCode.Unauthorized, "omdb_api_key",
        "OMDb rejected the configured API key (HTTP 401). Update omdb_api_key.")]
    [InlineData("TVDb", HttpStatusCode.Unauthorized, "tvdb_api_key",
        "TVDb rejected the configured API key (HTTP 401). Update tvdb_api_key.")]
    public async Task ExecuteAsync_MatchProviderAuthenticationFailure_EmitsJsonError(
        string providerName,
        HttpStatusCode statusCode,
        string settingName,
        string expectedError)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_auth_");
        var file = Path.Combine(root.FullName, "Sample.2026.mkv");
        await File.WriteAllTextAsync(file, "media");
        var diagnostics = new ProviderFailureDiagnostics();
        var pipeline = new Mock<IMatchingPipeline>(MockBehavior.Strict);
        pipeline.Setup(candidate => candidate.ProcessAsync(
                file,
                It.IsAny<CancellationToken>()))
            .Callback(() => diagnostics.RecordAuthenticationFailure(
                providerName,
                statusCode,
                settingName))
            .ReturnsAsync(MatchResult.NoMatch(MediaType.Movie));
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(candidate => candidate.AnalyzeAsync(
                file,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                file,
                MediaType.Movie,
                1,
                "Sample",
                null,
                null,
                2026,
                null,
                null,
                null));
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            analysisService: analysis.Object,
            matchingPipeline: pipeline.Object,
            providerFailureDiagnostics: diagnostics);
        var output = new RecordingConsoleOutput();

        try
        {
            var result = await executor.ExecuteAsync(
                new MatchRequest(
                    [file],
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
                    Output: new CommandOutputOptions(Format: CommandOutputFormat.Json)),
                CreateContext(root.FullName, output));

            result.Status.Should().Be("error");
            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle()
                .Which.Should().Be(expectedError);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_SeriesLookupRejectedKey_PreservesAllErrorsAndCandidates(bool hasResults)
    {
        var result = await ExecuteSeriesLookupAsync(
            hasResults ? [new MediaCandidate("10", "Dexter", MediaKinds.TvEpisode)] : [],
            diagnostics =>
            {
                diagnostics.RecordRequestFailure("TVDb", HttpStatusCode.TooManyRequests);
                diagnostics.RecordAuthenticationFailure("TVDb", HttpStatusCode.Unauthorized, "tvdb_api_key");
            });

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        result.EffectiveErrors.Should().Equal(
            "TVDb rate-limited the request (HTTP 429). Wait and try again.",
            "TVDb rejected the configured API key (HTTP 401). Update tvdb_api_key.");
        result.Items!.Value.GetArrayLength().Should().Be(hasResults ? 1 : 0);
        if (hasResults)
            result.Items.Value[0].GetProperty("title").GetString().Should().Be("Dexter");
    }

    [Fact]
    public async Task ExecuteAsync_SeriesLookupRecoversAfterUnauthorized_ReturnsSuccessfulCandidates()
    {
        var result = await ExecuteSeriesLookupAsync(
            [new MediaCandidate("10", "Dexter", MediaKinds.TvEpisode)],
            diagnostics => diagnostics.RecordUnavailable("tvdb", HttpStatusCode.Unauthorized));

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Status.Should().Be("success");
        result.EffectiveErrors.Should().BeEmpty();
        result.Items!.Value[0].GetProperty("title").GetString().Should().Be("Dexter");
    }

    private static Task<CommandExecutionResult> ExecuteSeriesLookupAsync(
        IReadOnlyList<MediaCandidate> candidates,
        Action<IProviderFailureDiagnostics> reportFailures)
    {
        var diagnostics = new ProviderFailureDiagnostics();
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(p => p.Id).Returns("tvdb");
        provider.SetupGet(p => p.DisplayName).Returns("TVDb");
        provider.SetupGet(p => p.SupportedKinds).Returns(MediaKinds.TvEpisode);
        provider.SetupGet(p => p.IsConfigured).Returns(true);
        provider.Setup(p => p.SearchAsync(It.IsAny<MediaSearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback(() => reportFailures(diagnostics))
            .ReturnsAsync(candidates);
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(s => s.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppSettings());
        var executor = CreateExecutor(settings.Object, Mock.Of<IFileOrganizationService>(),
            providerFailureDiagnostics: diagnostics, providerRegistry: new MediaProviderRegistry([provider.Object]));
        var output = new CommandOutputOptions(Format: CommandOutputFormat.Json);

        return executor.ExecuteAsync(
            new LookupRequest(LookupKind.Series, "Dexter", "tvdb", null, null, 10, output),
            CreateContext(Path.GetTempPath(), new RecordingConsoleOutput(), outputOptions: output));
    }

    [Fact]
    public async Task ExecuteAsync_SubtitleProviderForbidden_EmitsJsonError()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_opensubtitles_auth_");
        var file = Path.Combine(root.FullName, "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "media");
        var diagnostics = new ProviderFailureDiagnostics();
        var provider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("OpenSubtitles");
        provider.SetupGet(candidate => candidate.IsAvailable).Returns(true);
        provider.Setup(candidate => candidate.SearchAsync(
                "Dune.2021",
                "en",
                It.IsAny<CancellationToken>()))
            .Callback(() => diagnostics.RecordAuthenticationFailure(
                "OpenSubtitles",
                HttpStatusCode.Forbidden,
                "opensubtitles_api_key"))
            .ReturnsAsync([]);
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            subtitleProviders: [provider.Object],
            providerFailureDiagnostics: diagnostics);
        var output = new RecordingConsoleOutput();

        try
        {
            var result = await executor.ExecuteAsync(
                new SubtitleRequest(
                    file,
                    "en",
                    new CommandOutputOptions(Format: CommandOutputFormat.Json)),
                CreateContext(root.FullName, output));

            result.Status.Should().Be("error");
            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle()
                .Which.Should().Be(
                    "OpenSubtitles rejected the configured API key (HTTP 403). Update opensubtitles_api_key.");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_SubtitleProviderUnconfigured_NamesHostNeutralConfigCommand()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_opensubtitles_unconfigured_");
        var file = Path.Combine(root.FullName, "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "media");
        var provider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.IsAvailable).Returns(false);
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            subtitleProviders: [provider.Object]);

        try
        {
            var result = await executor.ExecuteAsync(
                new SubtitleRequest(
                    file,
                    "en",
                    new CommandOutputOptions(Format: CommandOutputFormat.Json)),
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle()
                .Which.Should().Be(
                    "No subtitle provider is configured. Set opensubtitles_api_key with the 'config set' command.");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ExecuteAsync_SubtitleRequestFailure_UsesRuntimeFailureExit(
        HttpStatusCode statusCode)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_opensubtitles_request_");
        var file = Path.Combine(root.FullName, "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "media");
        var diagnostics = new ProviderFailureDiagnostics();
        var provider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("OpenSubtitles");
        provider.SetupGet(candidate => candidate.IsAvailable).Returns(true);
        provider.Setup(candidate => candidate.SearchAsync(
                "Dune.2021",
                "en",
                It.IsAny<CancellationToken>()))
            .Callback(() => diagnostics.RecordRequestFailure(
                "OpenSubtitles",
                statusCode))
            .ReturnsAsync([]);
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            subtitleProviders: [provider.Object],
            providerFailureDiagnostics: diagnostics);

        try
        {
            var result = await executor.ExecuteAsync(
                new SubtitleRequest(
                    file,
                    "en",
                    new CommandOutputOptions(Format: CommandOutputFormat.Json)),
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.Status.Should().Be("error");
            result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
            result.Errors.Should().ContainSingle()
                .Which.Should().Contain($"HTTP {(int)statusCode}");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("prompt")]
    [InlineData("cancel")]
    [InlineData("batch")]
    public async Task ExecuteAsync_RenameHitsOne_SingleCandidatePromptsUnlessCancelledOrBatch(string mode)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_rename_hits_one_");
        var source = Path.Combine(root.FullName, "Synthetic.2026.mkv");
        await File.WriteAllBytesAsync(source, [0x53, 0x59, 0x4e, 0x54, 0x48]);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var operationPreview = new Mock<IOptionsRenamePreviewService>(MockBehavior.Strict);
        operationPreview.Setup(preview => preview.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<RenameAction>(),
                It.IsAny<MatchingOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                IReadOnlyList<string> files,
                string pattern,
                string outputRoot,
                RenameAction action,
                MatchingOptions options,
                CancellationToken _) =>
            {
                var candidate = new MatchIdentity(
                    MediaType.Movie, "Synthetic", 2026, null, null, null, "tmdb", "1",
                    ProviderKey: "tmdb");
                return new FileOrganizationPlan(
                    Guid.NewGuid(),
                    outputRoot,
                    action,
                    [
                        new FileOrganizationResult(
                            source,
                            Path.Combine(outputRoot, "Synthetic-2026.mkv"),
                            0.9f,
                            MediaType.Movie,
                            ["Ambiguous match requires explicit manual selection"],
                            false,
                            Candidates: [candidate])
                    ]);
            });
        var preview = operationPreview.As<IRenamePreviewService>();
        var interaction = new Mock<ICommandInteraction>(MockBehavior.Strict);
        if (mode == "prompt")
        {
            interaction.Setup(value => value.SelectAsync(
                    It.IsAny<string>(),
                    It.IsAny<IReadOnlyList<CommandSelectionOption>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync("0");
        }
        else if (mode == "cancel")
        {
            interaction.Setup(value => value.SelectAsync(
                    It.IsAny<string>(),
                    It.IsAny<IReadOnlyList<CommandSelectionOption>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);
        }
        var movieProvider = new Mock<IMovieProvider>();
        movieProvider.SetupGet(value => value.Name).Returns("tmdb");
        SetProviderId(movieProvider, "tmdb");
        var executor = CreateExecutor(
            settings.Object,
            new Mock<IFileOrganizationService>(MockBehavior.Strict).Object,
            previewService: preview.Object,
            movieProviders: [movieProvider.Object]);
        var request = RenameRequestWith(
            noGuess: true,
            dryRun: true,
            hitsSpecified: true,
            output: new CommandOutputOptions(Batch: mode == "batch")) with
        {
            Paths = [source],
            Action = RenameAction.Test,
            Hits = 1,
            ProviderSelection = new ProviderSelectionOptions(
                Provider: "tmdb",
                MovieProvider: null,
                EpisodeProvider: null,
                ProviderId: null,
                ImdbId: null,
                TmdbId: null,
                TvdbId: null,
                TvmazeId: null,
                CandidateIndex: null)
        };

        try
        {
            var result = await executor.ExecuteAsync(
                request,
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    interaction.Object,
                    new CommandOutputOptions(Batch: mode == "batch")));

            if (mode == "cancel")
                result.ExitCode.Should().Be(
                    MediaMatchExitCodes.Success,
                    string.Join(Environment.NewLine, result.Errors ?? []));
            else
                result.ExitCode.Should().Be(
                    MediaMatchExitCodes.Success,
                    string.Join(Environment.NewLine, result.Errors ?? []));
            if (mode == "batch")
            {
                interaction.Verify(
                    value => value.SelectAsync(
                        It.IsAny<string>(),
                        It.IsAny<IReadOnlyList<CommandSelectionOption>>(),
                        It.IsAny<CancellationToken>()),
                    Times.Never);
            }
            else
            {
                interaction.Verify(
                    value => value.SelectAsync(
                        It.IsAny<string>(),
                        It.IsAny<IReadOnlyList<CommandSelectionOption>>(),
                        It.IsAny<CancellationToken>()),
                    Times.Once);
            }
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_LegacySentinelReplacement_FailsPreviewWithoutMutation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_legacy_rule_");
        var source = Path.Combine(root.FullName, "Synthetic.2026.mkv");
        await File.WriteAllBytesAsync(source, [0x53, 0x59, 0x4e, 0x54, 0x48]);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var rule = System.Text.Json.JsonSerializer.Deserialize<ReplacementRule>("\"foo\"");
        rule.Should().NotBeNull();
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var organization = new Mock<IFileOrganizationService>(MockBehavior.Strict);
        var executor = CreateExecutor(
            settings.Object,
            organization.Object,
            previewService: preview.Object);
        var request = RenameRequestWith(
            dryRun: false,
            output: new CommandOutputOptions()) with
        {
            Paths = [source],
            Action = RenameAction.Test,
            ReplacementsBefore = [rule!]
        };

        try
        {
            var result = await executor.ExecuteAsync(
                request,
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle()
                .Which.Should().Contain("foo");
            preview.VerifyNoOtherCalls();
            organization.VerifyNoOtherCalls();
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_AmbiguousMatch_BatchLimitsHitsAndInteractiveCancelStopsLookup(bool batch)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_hits_");
        var files = new[]
        {
            Path.Combine(root.FullName, "One.mkv"),
            Path.Combine(root.FullName, "Two.mkv")
        };
        foreach (var file in files)
            await File.WriteAllTextAsync(file, "media");
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var analysis = new Mock<IMediaAnalysisService>();
        analysis.Setup(service => service.AnalyzeAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string file, CancellationToken _) =>
                new MediaAnalysisResult(
                    file,
                    MediaType.Movie,
                    1,
                    Path.GetFileNameWithoutExtension(file),
                    null,
                    null,
                    2026,
                    null,
                    null,
                    null));
        var pipeline = new Mock<IMatchingPipeline>();
        pipeline.Setup(service => service.ProcessAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchResult(
                MediaType.Movie,
                0.9f,
                "tmdb",
                Movie: new Movie("Match", 2026, TmdbId: 1),
                Candidates:
                [
                    new MatchIdentity(MediaType.Movie, "One", 2026, null, null, null, "tmdb", "1"),
                    new MatchIdentity(MediaType.Movie, "Two", 2026, null, null, null, "tmdb", "2"),
                    new MatchIdentity(MediaType.Movie, "Three", 2026, null, null, null, "tmdb", "3")
                ]));
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            analysisService: analysis.Object,
            matchingPipeline: pipeline.Object);

        try
        {
            var result = await executor.ExecuteAsync(
                new MatchRequest(
                    files,
                    Recursive: false,
                    NoCache: false,
                    Preset: null,
                    Mask: null,
                    IgnorePatterns: [],
                    MediaType: null,
                    ProviderSelection: null,
                    Hits: 2,
                    DetectOnly: false,
                    Language: null,
                    Output: new CommandOutputOptions(Batch: batch)),
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    batch ? new RejectingInteraction() : new SelectingInteraction(null),
                    new CommandOutputOptions(Batch: batch)));

            if (!batch)
            {
                result.ExitCode.Should().Be(MediaMatchExitCodes.Cancelled);
                result.Items.Should().BeNull();
                pipeline.Verify(service => service.ProcessAsync(
                    It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
                return;
            }

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            var items = result.Items!.Value;
            items.GetArrayLength().Should().Be(2);
            items[0].GetProperty("candidates").GetArrayLength().Should().Be(2);
            items[1].GetProperty("candidates").GetArrayLength().Should().Be(2);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_NestedResponseRelativeFileUsesInvocationDirectoryNotProcessCwd()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_response_");
        var invocation = Directory.CreateDirectory(
            Path.Combine(root.FullName, "invocation")).FullName;
        var file = Path.Combine(invocation, "synthetic file.json");
        await File.WriteAllTextAsync(
            file,
            "{\"movie_pattern\":\"SYNTHETIC-NATIVE-INVOCATION-PATTERN\"}");
        var decoyName = ".native-response-decoy-" + Guid.NewGuid().ToString("N");
        var processDecoy = Path.Combine(Directory.GetCurrentDirectory(), decoyName);
        Directory.CreateDirectory(processDecoy);
        var processCwd = Directory.GetCurrentDirectory();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(invocation, "outer.rsp"),
                "@" + decoyName + "/nested.rsp");
            var invocationNested = Directory.CreateDirectory(
                Path.Combine(invocation, decoyName)).FullName;
            await File.WriteAllTextAsync(
                Path.Combine(invocationNested, "nested.rsp"),
                "# comment\n--config-path \"synthetic file.json\"");
            await File.WriteAllTextAsync(
                Path.Combine(processDecoy, "nested.rsp"),
                "--config-ignore");
            var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
            var executor = CreateExecutor(
                settings.Object,
                Mock.Of<IFileOrganizationService>());
            var commandLine = new MediaMatchCommandLine(
                executor,
                new RegisteredDataSourceCatalog([], []));
            var output = new RecordingConsoleOutput();

            var exitCode = await commandLine.InvokeAsync(
                ["config", "get", "movie_pattern", "@outer.rsp", "--format", "json"],
                output,
                new RejectingInteraction(),
                invocation);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            Directory.GetCurrentDirectory().Should().Be(processCwd);
            var result = output.Events.OfType<CommandResultEvent>()
                .Should().ContainSingle().Which.Result;
            result.Items!.Value.GetProperty("value").GetString()
                .Should().Be("SYNTHETIC-NATIVE-INVOCATION-PATTERN");
            settings.VerifyNoOtherCalls();
        }
        finally
        {
            Directory.Delete(processDecoy, recursive: true);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ExplicitFileAndIgnoreControlNativeConfigurationScope()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_config_scope_");
        try
        {
            var file = Path.Combine(root.FullName, "synthetic.json");
            await File.WriteAllTextAsync(
                file,
                "{\"tmdb_api_key\":\"SYNTHETIC-NATIVE-FILE-KEY\"}");
            var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
            var executor = CreateExecutor(
                settings.Object,
                Mock.Of<IFileOrganizationService>());

            var fileOutput = new CommandOutputOptions(ConfigurationPath: file);
            var fileResult = await executor.ExecuteAsync(
                new ConfigGetRequest(
                    "tmdb_api_key",
                    Reveal: false,
                    fileOutput),
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: fileOutput));
            var ignoreOutput = new CommandOutputOptions(IgnoreConfiguration: true);
            var ignoredResult = await executor.ExecuteAsync(
                new ConfigGetRequest(
                    "tmdb_api_key",
                    Reveal: false,
                    ignoreOutput),
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: ignoreOutput));

            fileResult.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            fileResult.Items!.Value.GetProperty("value").GetString().Should().Be("****");
            ignoredResult.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            ignoredResult.Items!.Value.GetProperty("value").GetString()
                .Should().Be("<not set>");
            settings.Verify(
                repository => repository.LoadAsync(It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("config set")]
    [InlineData("context set")]
    [InlineData("context unset")]
    [InlineData("context clear")]
    public async Task ExecuteAsync_ConfigIgnoreSet_IsRejectedBeforeSideEffects(string command)
    {
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview.Object);
        var output = new CommandOutputOptions(IgnoreConfiguration: true);
        CommandRequest request = command switch
        {
            "context set" => new ContextSetRequest("language", "es", output),
            "context unset" => new ContextUnsetRequest([], true, output),
            "context clear" => new ContextUnsetRequest([], true, output) { Command = "context clear" },
            _ => new ConfigSetRequest("tmdb_api_key", "ignored", output)
        };

        var result = await executor.ExecuteAsync(
            request,
            CreateContext(Path.GetTempPath(), new RecordingConsoleOutput(), outputOptions: output));

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        settings.VerifyNoOtherCalls();
        preview.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_NativeRegisteredPostAction_IsRejectedWithoutExecutionOrOrganization()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_registered_post_action_");
        var source = Path.Combine(root.FullName, "Synthetic.2026.mkv");
        await File.WriteAllBytesAsync(source, [0x53, 0x59, 0x4e, 0x54, 0x48]);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var organization = new Mock<IFileOrganizationService>(MockBehavior.Strict);
        var action = new Mock<IPostProcessAction>(MockBehavior.Strict);
        action.SetupGet(value => value.Name).Returns("recording");
        action.SetupGet(value => value.IsAvailable).Returns(true);
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(value => value.Name).Returns("tmdb");
        SetProviderId(movieProvider, "tmdb");
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(value => value.Name).Returns("tvmaze");
        SetProviderId(episodeProvider, "tvmaze");
        var executor = CreateExecutor(
            settings.Object,
            organization.Object,
            previewService: preview.Object,
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object],
            postActions: [action.Object]);
        var request = RenameRequestWith(output: new CommandOutputOptions()) with
        {
            Paths = [source],
            Action = RenameAction.Move,
            PostActions = "recording"
        };

        try
        {
            var result = await executor.ExecuteAsync(
                request,
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle()
                .Which.Should().Contain("Native console post-actions are not supported")
                .And.NotContain("mediamatch");
            action.Verify(
                value => value.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()),
                Times.Never);
            settings.Verify(
                repository => repository.LoadAsync(It.IsAny<CancellationToken>()),
                Times.Once);
            preview.VerifyNoOtherCalls();
            organization.VerifyNoOtherCalls();
            movieProvider.As<IProviderIdentity>().VerifyGet(
                value => value.ProviderId,
                Times.AtLeastOnce);
            movieProvider.VerifyNoOtherCalls();
            episodeProvider.As<IProviderIdentity>().VerifyGet(
                value => value.ProviderId,
                Times.AtLeastOnce);
            episodeProvider.VerifyNoOtherCalls();
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_NativeUnknownPostAction_IsRedactedAndStopsBeforePreviewOrProviders()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_unknown_post_action_");
        var source = Path.Combine(root.FullName, "Synthetic.2026.mkv");
        await File.WriteAllBytesAsync(source, [0x53, 0x59, 0x4e, 0x54, 0x48]);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var tokenLikeArgument = "token=Bearer-super-secret-token-123";
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var organization = new Mock<IFileOrganizationService>(MockBehavior.Strict);
        var action = new Mock<IPostProcessAction>(MockBehavior.Strict);
        action.SetupGet(value => value.Name).Returns("recording");
        action.SetupGet(value => value.IsAvailable).Returns(true);
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(value => value.Name).Returns("tmdb");
        SetProviderId(movieProvider, "tmdb");
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(value => value.Name).Returns("tvmaze");
        SetProviderId(episodeProvider, "tvmaze");
        var executor = CreateExecutor(
            settings.Object,
            organization.Object,
            previewService: preview.Object,
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object],
            postActions: [action.Object]);
        var request = RenameRequestWith(output: new CommandOutputOptions()) with
        {
            Paths = [source],
            Action = RenameAction.Move,
            PostActions = tokenLikeArgument
        };

        try
        {
            var result = await executor.ExecuteAsync(
                request,
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle()
                .Which.Should().Contain("Unsupported post-action");
            result.Errors[0].Should().NotContain(tokenLikeArgument);
            action.Verify(
                value => value.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()),
                Times.Never);
            settings.Verify(
                repository => repository.LoadAsync(It.IsAny<CancellationToken>()),
                Times.Once);
            preview.VerifyNoOtherCalls();
            organization.VerifyNoOtherCalls();
            movieProvider.As<IProviderIdentity>().VerifyGet(
                value => value.ProviderId,
                Times.AtLeastOnce);
            movieProvider.VerifyNoOtherCalls();
            episodeProvider.As<IProviderIdentity>().VerifyGet(
                value => value.ProviderId,
                Times.AtLeastOnce);
            episodeProvider.VerifyNoOtherCalls();
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ConfigSetReplacementObjectLiteralEquals_IsPersistedAsTypedRule()
    {
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var existing = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                ReplacementsBefore = [ReplacementRule.Parse("Existing=Keep")]
            }
        };
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        settings.Setup(repository => repository.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(existing))
            .Returns(Task.CompletedTask);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>());
        var request = new ConfigSetRequest(
            "replace_before",
            """{"A=B":"C"}""",
            new CommandOutputOptions());

        var result = await executor.ExecuteAsync(
            request,
            CreateContext(Path.GetTempPath(), new RecordingConsoleOutput()));

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        existing.CommandDefaults.ReplacementsBefore
            .Should().ContainSingle()
            .Which.Should().Be(new ReplacementRule("A=B", "C"));
        settings.Verify(
            repository => repository.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        settings.Verify(
            repository => repository.SaveAsync(
                It.IsAny<AppSettings>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_InvalidMergedIgnore_FailsAfterDefaultsBeforePreview()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_merged_validation_");
        var source = Path.Combine(root.FullName, "The.Matrix.1999.mkv");
        await File.WriteAllBytesAsync(source, [0x31, 0x32, 0x33]);
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings
            {
                CommandDefaults = new CommandDefaultSettings
                {
                    Ignore = ["["],
                    DryRun = true
                }
            });
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview.Object);
        var request = RenameRequestWith(dryRun: false) with
        {
            Paths = [source],
            ExplicitOptions = CommandOptionPresence.Exact([])
        };

        try
        {
            var result = await executor.ExecuteAsync(
                request,
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: new CommandOutputOptions()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle()
                .Which.Should().Contain("Invalid --ignore regular expression");
            preview.VerifyNoOtherCalls();
            settings.Verify(
                repository => repository.LoadAsync(It.IsAny<CancellationToken>()),
                Times.Once);
            (await File.ReadAllBytesAsync(source)).Should().Equal([0x31, 0x32, 0x33]);
            Directory.EnumerateFileSystemEntries(root.FullName)
                .Should().ContainSingle()
                .Which.Should().Be(source);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ConfigIgnoreGet_UsesDefaultsWithoutLoadingPersistence()
    {
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var output = new CommandOutputOptions(IgnoreConfiguration: true);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>());

        var result = await executor.ExecuteAsync(
            new ConfigGetRequest("tmdb_api_key", Reveal: false, output),
            CreateContext(Path.GetTempPath(), new RecordingConsoleOutput(), outputOptions: output));

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Items!.Value.GetProperty("value").GetString().Should().Be("<not set>");
        settings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_SettingsPersistenceFailure_ReturnsUsageAndRedactsSecret()
    {
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SettingsPersistenceException("api_key=secret-token"));
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>());

        var result = await executor.ExecuteAsync(
            new ScanRequest(
                [Path.GetTempPath()],
                Recursive: false,
                NoCache: false,
                Preset: null,
                Mask: null,
                IgnorePatterns: [],
                MediaType: null,
                ProviderSelection: null,
                Output: new CommandOutputOptions()),
            CreateContext(Path.GetTempPath(), new RecordingConsoleOutput()));

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        result.EffectiveErrors.Should().ContainSingle()
            .Which.Should().NotContain("secret-token");
    }

    [Fact]
    public async Task ExecuteAsync_ScanRequest_UsesInvocationDirectoryAndWritesStructuredEvents()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_scan_");
        var file = Path.Combine(root.FullName, "Sample.2026.mkv");
        await File.WriteAllTextAsync(file, "media");
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var output = new RecordingConsoleOutput();
        var context = CreateContext(root.FullName, output);
        var executor = CreateExecutor(settings.Object, Mock.Of<IFileOrganizationService>());

        try
        {
            var result = await executor.ExecuteAsync(
                new ScanRequest(
                    ["Sample.2026.mkv"],
                    Recursive: false,
                    NoCache: false,
                    Preset: null,
                    Mask: null,
                    IgnorePatterns: [],
                    MediaType: null,
                    ProviderSelection: null,
                    Output: new CommandOutputOptions()),
                context);

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            output.Events.Should().Contain(@event =>
                @event is CommandProgressEvent &&
                ((CommandProgressEvent)@event).CurrentItem == file);
            output.Events.Should().Contain(@event =>
                @event is CommandDiffEvent &&
                ((CommandDiffEvent)@event).OriginalPath == file);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ConfigIgnoreRename_ReusesFormattingAndDefaultSettingsWithoutPersistence()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_rename_options_");
        var outputRoot = Path.Combine(root.FullName, "library");
        var source = Path.Combine(root.FullName, "The.Movie.2020.mkv");
        await File.WriteAllTextAsync(source, "media");
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var requestContext = new MetadataRequestContext();
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var parsedPreview = preview.As<IParsedMetadataRenamePreviewService>();
        string? observedPattern = null;
        string? observedLanguage = null;
        IReadOnlyList<ReplacementRule>? observedReplacementsBefore = null;
        parsedPreview.Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<RenameAction>(),
                It.IsAny<ParsedMetadataTransformOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                IReadOnlyList<string> files,
                string pattern,
                string destinationRoot,
                RenameAction action,
                ParsedMetadataTransformOptions transformOptions,
                CancellationToken _) =>
            {
                observedPattern = pattern;
                observedLanguage = requestContext.Language;
                observedReplacementsBefore = transformOptions.ReplacementRulesBefore;
                return new FileOrganizationPlan(
                    Guid.NewGuid(),
                    destinationRoot,
                    action,
                    [
                        new FileOrganizationResult(
                            files[0],
                            Path.Combine(destinationRoot, "The Movie (2020).mkv"),
                            1,
                            MediaType.Movie,
                            [],
                            true)
                    ]);
            });
        var options = new CommandOutputOptions(IgnoreConfiguration: true);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview.Object,
            metadataRequestContext: requestContext);

        try
        {
            var result = await executor.ExecuteAsync(
                new RenameRequest(
                    Paths: [source],
                    Pattern: null,
                    MovieFormat: "{n} ({y})",
                    EpisodeFormat: null,
                    OutputRoot: null,
                    MovieOutputRoot: outputRoot,
                    EpisodeOutputRoot: null,
                    DryRun: true,
                    Recursive: false,
                    NoCache: false,
                    Preset: null,
                    Mask: null,
                    IgnorePatterns: [],
                    MediaType: null,
                    Action: RenameAction.Move,
                    PostActions: null,
                    SavePlanPath: null,
                    PlanPath: null,
                    Confirmed: false,
                    NoGuess: false,
                    NoOverwrite: true,
                    Lowercase: true,
                    Scene: true,
                    Language: "fr",
                    ReplacementsBefore: [ReplacementRule.Parse(@"\s=.")],
                    ReplacementsAfter: [ReplacementRule.Parse("The=Release")],
                    ProviderSelection: null,
                    Hits: 10,
                    HitsSpecified: false,
                    Output: options),
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: options));

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            observedPattern.Should().Contain("{n}");
            observedPattern.Should().Contain("{y}");
            observedLanguage.Should().Be("fr");
            observedReplacementsBefore.Should().Equal(ReplacementRule.Parse(@"\s=."));
            result.Items!.Value[0].GetProperty("newPath").GetString()
                .Should().Be(Path.Combine(outputRoot, "release.movie.2020.mkv"));
            settings.VerifyNoOtherCalls();
            requestContext.Settings.Should().BeNull();
            requestContext.Language.Should().BeNull();
            File.ReadAllText(source).Should().Be("media");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_FileDefaultsAndExplicitReplacement_UseNativeParserAndRealPreview()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_file_defaults_");
        var fileOutput = Directory.CreateDirectory(Path.Combine(root.FullName, "file-output")).FullName;
        var explicitOutput = Directory.CreateDirectory(Path.Combine(root.FullName, "explicit-output")).FullName;
        var source = Path.Combine(root.FullName, "The.Matrixx.1999.mkv");
        var nfo = Path.ChangeExtension(source, ".nfo");
        await File.WriteAllBytesAsync(source, [0x31, 0x32, 0x33]);
        await File.WriteAllTextAsync(
            nfo,
            "<movie><title>The Matrix</title><year>1999</year></movie>");
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var nfoBytes = await File.ReadAllBytesAsync(nfo);
        var file = Path.Combine(root.FullName, "command-defaults.json");
        await File.WriteAllTextAsync(file,
            $$"""
            {
              "dry_run": true,
              "replace_before": ["Matrixx=Matrix"],
              "replace_after": ["Matrix=Matrix"],
              "output": "{{fileOutput.Replace("\\", "\\\\")}}",
              "format": "json"
            }
            """);
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Native",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Native", 1999, TmdbId: 603)]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.Is<Movie>(movie => movie.Name == "The Native"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "The Native",
                1999,
                603,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));
        var pipeline = new MatchingPipeline([], [provider.Object]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext());
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog([provider.Object], []));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "rename", "--path", source, "--pattern", "{fn}",
                    "--config-path", file,
                    "--replace-before", "Matrixx=Native",
                    "--replace-after", "Matrix=Native",
                    "--movie-directory", explicitOutput,
                    "--json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            var diffs = output.Events.OfType<CommandDiffEvent>().ToArray();
            diffs.Should().ContainSingle(diff =>
                diff.NewPath == Path.Combine(explicitOutput, "The.Native.1999.mkv"));
            diffs.Should().ContainSingle(diff =>
                diff.NewPath == Path.Combine(explicitOutput, "The.Native.1999.nfo"));
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
            (await File.ReadAllBytesAsync(nfo)).Should().Equal(nfoBytes);
            Directory.EnumerateFileSystemEntries(explicitOutput).Should().BeEmpty();
            Directory.EnumerateFileSystemEntries(fileOutput).Should().BeEmpty();
            provider.Verify(candidate => candidate.SearchAsync(
                "The Native",
                1999,
                It.IsAny<CancellationToken>()),
                Times.Once);
            settings.Verify(
                repository => repository.LoadAsync(It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_MixedAutoDefaults_RoutesOnlyDetectedDomainProvidersAndKeepsMusicPerItem()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_mixed_defaults_");
        var movie = Path.Combine(root.FullName, "Dune.2021.mkv");
        var episode = Path.Combine(root.FullName, "Breaking.Bad.S01E01.1080p.mkv");
        var music = Path.Combine(root.FullName, "Synthetic.Artist-Song.mp3");
        await File.WriteAllBytesAsync(movie, [0x4d, 0x4f, 0x56]);
        await File.WriteAllBytesAsync(episode, [0x45, 0x50, 0x49]);
        await File.WriteAllBytesAsync(music, [0x4d, 0x50, 0x33]);

        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("MovieConfigured");
        SetProviderId(movieProvider, "movieconfigured");
        movieProvider.Setup(provider => provider.SearchAsync(
                "Dune",
                2021,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("Dune", 2021, TmdbId: 438631)]);
        movieProvider.Setup(provider => provider.GetMovieInfoAsync(
                It.Is<Movie>(candidate => candidate.TmdbId == 438631),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "Dune",
                2021,
                438631,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));

        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeConfigured");
        SetProviderId(episodeProvider, "episodeconfigured");
        episodeProvider.Setup(provider => provider.SearchAsync(
                "Breaking Bad",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("Breaking Bad", 1399)]);
        episodeProvider.Setup(provider => provider.GetEpisodesAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("Breaking Bad", 1, 1, "Pilot")]);
        episodeProvider.Setup(provider => provider.GetSeriesInfoAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Breaking Bad", "1399", null, null, null, null, null, []));

        var wrongMovieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        wrongMovieProvider.SetupGet(provider => provider.Name).Returns("WrongMovie");
        SetProviderId(wrongMovieProvider, "wrongmovie");
        var wrongEpisodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        wrongEpisodeProvider.SetupGet(provider => provider.Name).Returns("WrongEpisode");
        SetProviderId(wrongEpisodeProvider, "wrongepisode");

        var pipeline = new MatchingPipeline(
            [episodeProvider.Object, wrongEpisodeProvider.Object],
            [movieProvider.Object, wrongMovieProvider.Object]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured",
                EpisodeApi = "EpisodeConfigured"
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(service => service.AnalyzeAsync(movie, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                movie, MediaType.Movie, 1, "Dune", null, null, 2021, null, null, null));
        analysis.Setup(service => service.AnalyzeAsync(episode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                episode, MediaType.TvSeries, 1, "Breaking Bad", 1, 1, null, null, null, null));
        analysis.Setup(service => service.AnalyzeAsync(music, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                music, MediaType.Music, 1, "Synthetic Artist", null, null, null, null, null, null));

        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            analysisService: analysis.Object,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object, wrongMovieProvider.Object],
            episodeProviders: [episodeProvider.Object, wrongEpisodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object, wrongMovieProvider.Object],
                [episodeProvider.Object, wrongEpisodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                ["match", "--path", root.FullName, "--recursive", "--format", "json"],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            var items = output.Events.OfType<CommandResultEvent>()
                .Should().ContainSingle().Which.Result.Items!.Value;
            items.GetArrayLength().Should().Be(3);

            var movieItem = items.EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == movie);
            movieItem.GetProperty("mediaType").GetString().Should().Be("Movie");
            movieItem.GetProperty("provider").GetString().Should().Be("MovieConfigured");

            var episodeItem = items.EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == episode);
            episodeItem.GetProperty("mediaType").GetString().Should().Be("TvSeries");
            episodeItem.GetProperty("provider").GetString().Should().Be("EpisodeConfigured");

            var musicItem = items.EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == music);
            musicItem.GetProperty("mediaType").GetString().Should().Be("Music");
            musicItem.GetProperty("provider").GetString().Should().Be("none");

            movieProvider.Verify(
                provider => provider.SearchAsync(
                    "Dune",
                    2021,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            episodeProvider.Verify(
                provider => provider.SearchAsync(
                    "Breaking Bad",
                    It.IsAny<CancellationToken>()),
                Times.Once);
            wrongMovieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            wrongEpisodeProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_InvalidMixedDefault_FailsBeforeDiscoveryOrProviderMutation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_invalid_defaults_");
        var movie = Path.Combine(root.FullName, "Dune.2021.mkv");
        await File.WriteAllBytesAsync(movie, [0x4d, 0x4f, 0x56]);
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("MovieConfigured");
        SetProviderId(movieProvider, "movieconfigured");
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeConfigured");
        SetProviderId(episodeProvider, "episodeconfigured");
        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            [movieProvider.Object]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MissingMovieProvider",
                EpisodeApi = "EpisodeConfigured"
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                ["match", "--path", root.FullName, "--format", "json"],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            output.Events.OfType<CommandResultEvent>().Should().ContainSingle()
                .Which.Result.EffectiveErrors.Should().Contain(
                    error => error.Contains("MissingMovieProvider")
                        && error.Contains("not registered"));
            movieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            episodeProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_ConfiguredMixedDirectRename_IsRejectedBeforeProviderOrFileMutation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_mixed_direct_apply_");
        var source = Path.Combine(root.FullName, "Dune.2021.mkv");
        await File.WriteAllBytesAsync(source, [0x4d, 0x4f, 0x56]);
        var sourceBytes = await File.ReadAllBytesAsync(source);

        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("MovieConfigured");
        SetProviderId(movieProvider, "movieconfigured");
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeConfigured");
        SetProviderId(episodeProvider, "episodeconfigured");
        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            [movieProvider.Object]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured",
                EpisodeApi = "EpisodeConfigured"
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                ["rename", "--path", source, "--format", "json"],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            output.Events.OfType<CommandResultEvent>().Should().ContainSingle()
                .Which.Result.EffectiveErrors.Should().Contain(
                    error => error.Contains("Provider-only rename is restricted")
                        && error.Contains("--dry-run"));
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
            movieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            episodeProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_OnlyMovieDefault_EpisodeFileRemainsAutomaticAndMovieProviderIsNotCalled()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_movie_default_episode_");
        var episode = Path.Combine(root.FullName, "Breaking.Bad.S01E01.1080p.mkv");
        await File.WriteAllBytesAsync(episode, [0x45, 0x50, 0x49]);

        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("MovieConfigured");
        SetProviderId(movieProvider, "movieconfigured");
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeConfigured");
        episodeProvider.Setup(provider => provider.SearchAsync(
                "Breaking Bad",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("Breaking Bad", 1399)]);
        episodeProvider.Setup(provider => provider.GetEpisodesAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("Breaking Bad", 1, 1, "Pilot")]);
        episodeProvider.Setup(provider => provider.GetSeriesInfoAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Breaking Bad", "1399", null, null, null, null, null, []));

        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            [movieProvider.Object]);
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured"
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(service => service.AnalyzeAsync(episode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                episode, MediaType.TvSeries, 1, "Breaking Bad", 1, 1, null, null, null, null));
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            analysisService: analysis.Object,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                ["match", "--path", episode, "--format", "json"],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            episodeProvider.Verify(
                provider => provider.SearchAsync(
                    "Breaking Bad",
                    It.IsAny<CancellationToken>()),
                Times.Once);
            movieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_DetectOnlyIgnoresConfiguredDefaultsWithoutProviderCalls()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_detect_only_");
        var source = Path.Combine(root.FullName, "Dune.2021.mkv");
        await File.WriteAllBytesAsync(source, [0x4d, 0x4f, 0x56]);

        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("MovieConfigured");
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeConfigured");
        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            [movieProvider.Object]);
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured",
                EpisodeApi = "EpisodeConfigured"
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(service => service.AnalyzeAsync(source, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                source, MediaType.Movie, 1, "Dune", null, null, 2021, null, null, null));
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            analysisService: analysis.Object,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                ["match", "--path", source, "--detect-only", "--format", "json"],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            movieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            episodeProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_ExplicitMovieDefaultSuppressesConfiguredEpisodeProvider()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_explicit_movie_only_");
        var episode = Path.Combine(root.FullName, "Breaking.Bad.S01E01.1080p.mkv");
        await File.WriteAllBytesAsync(episode, [0x45, 0x50, 0x49]);

        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("MovieConfigured");
        SetProviderId(movieProvider, "movieconfigured");
        // A second, unconfigured episode provider distinguishes the unrouted automatic
        // chain (queries every registered provider) from the configured episode route
        // (queries only EpisodeConfigured).
        var automaticEpisodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        automaticEpisodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeAutomatic");
        SetProviderId(automaticEpisodeProvider, "episodeautomatic");
        automaticEpisodeProvider.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeConfigured");
        SetProviderId(episodeProvider, "episodeconfigured");
        episodeProvider.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var pipeline = new MatchingPipeline(
            [automaticEpisodeProvider.Object, episodeProvider.Object],
            [movieProvider.Object]);
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured",
                EpisodeApi = "EpisodeConfigured"
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(service => service.AnalyzeAsync(episode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                episode, MediaType.TvSeries, 1, "Breaking Bad", 1, 1, null, null, null, null));
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            analysisService: analysis.Object,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [automaticEpisodeProvider.Object, episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [automaticEpisodeProvider.Object, episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "match",
                    "--path",
                    episode,
                    "--movie-api",
                    "MovieConfigured",
                    "--format",
                    "json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            // The explicit movie route replaces the whole configured selection, so the
            // episode file is unrouted: the automatic chain queries the unconfigured
            // provider, which a configured EpisodeConfigured-only route never would.
            automaticEpisodeProvider.Verify(
                provider => provider.SearchAsync(
                    "Breaking Bad",
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            movieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_CandidateWithDefaults_MixedUnknownStaysPerItemNoMatch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_candidate_defaults_");
        var movie = Path.Combine(root.FullName, "Dune.2021.mkv");
        var episode = Path.Combine(root.FullName, "Breaking.Bad.S01E01.1080p.mkv");
        var unknown = Path.Combine(root.FullName, "unrecognized.mkv");
        await File.WriteAllBytesAsync(movie, [0x4d, 0x4f, 0x56]);
        await File.WriteAllBytesAsync(episode, [0x45, 0x50, 0x49]);
        await File.WriteAllBytesAsync(unknown, [0x55, 0x4e, 0x4b]);

        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("MovieConfigured");
        SetProviderId(movieProvider, "movieconfigured");
        movieProvider.Setup(provider => provider.SearchAsync(
                "Dune",
                2021,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new Movie("Dune", 2021, TmdbId: 438631),
                new Movie("Dune Two", 2021, TmdbId: 438632)
            ]);
        movieProvider.Setup(provider => provider.GetMovieInfoAsync(
                It.Is<Movie>(candidate => candidate.TmdbId == 438632),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "Dune Two",
                2021,
                438632,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));

        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("EpisodeConfigured");
        SetProviderId(episodeProvider, "episodeconfigured");
        episodeProvider.Setup(provider => provider.SearchAsync(
                "Breaking Bad",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new SearchResult("Breaking Bad", 1398),
                new SearchResult("Breaking Bad", 1399)
            ]);
        episodeProvider.Setup(provider => provider.GetEpisodesAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("Breaking Bad", 1, 1, "Pilot")]);
        episodeProvider.Setup(provider => provider.GetSeriesInfoAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Breaking Bad", "1399", null, null, null, null, null, []));

        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            [movieProvider.Object]);
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured",
                EpisodeApi = "EpisodeConfigured"
            }
        };
        var settingsRepository = new Mock<ISettingsRepository>(MockBehavior.Strict);
        settingsRepository.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(service => service.AnalyzeAsync(movie, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                movie, MediaType.Movie, 1, "Dune", null, null, 2021, null, null, null));
        analysis.Setup(service => service.AnalyzeAsync(episode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                episode, MediaType.TvSeries, 1, "Breaking Bad", 1, 1, null, null, null, null));
        analysis.Setup(service => service.AnalyzeAsync(unknown, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                unknown, MediaType.Unknown, 1, "unrecognized", null, null, null, null, null, null));
        var executor = CreateExecutor(
            settingsRepository.Object,
            Mock.Of<IFileOrganizationService>(),
            analysisService: analysis.Object,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                ["match", "--path", root.FullName, "--candidate", "2", "--format", "json"],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            var items = output.Events.OfType<CommandResultEvent>()
                .Should().ContainSingle().Which.Result.Items!.Value;
            items.GetArrayLength().Should().Be(3);
            var unknownItem = items.EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == unknown);
            unknownItem.GetProperty("isMatch").GetBoolean().Should().BeFalse();
            unknownItem.GetProperty("provider").GetString().Should().Be("none");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_ExplicitEpisodeImdbIdArgv_IsRejectedBeforeNativePipeline()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_episode_imdb_id_");
        var source = Path.Combine(root.FullName, "Breaking.Bad.S01E01.1080p.mkv");
        await File.WriteAllBytesAsync(source, [0x21, 0x22, 0x23]);

        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(episodeProvider, "tmdb");
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(movieProvider, "tmdb");
        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            [movieProvider.Object]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var executor = CreateExecutor(
            new Mock<ISettingsRepository>(MockBehavior.Strict).Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "rename", "--path", source,
                    "--media", "episode",
                    "--id-imdb", "tt0133093",
                    "--config-ignore", "--dry-run", "--json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            output.Events.OfType<CommandResultEvent>().Should().ContainSingle()
                .Which.Result.EffectiveErrors.Should().Contain(
                    error => error.Contains("conflicts with the provider or ID domain"));
            episodeProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            movieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_ExplicitEpisodeTmdbId_UsesEpisodeIdentityProviderOnly()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_episode_tmdb_id_");
        var outputRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "library")).FullName;
        var source = Path.Combine(root.FullName, "Breaking.Bad.S01E01.1080p.mkv");
        await File.WriteAllBytesAsync(source, [0x21, 0x22, 0x23]);
        var sourceBytes = await File.ReadAllBytesAsync(source);

        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(episodeProvider, "tmdb");
        episodeProvider.As<IExactIdMetadataProvider>();
        episodeProvider.Setup(provider => provider.GetEpisodesAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("Breaking Bad", 1, 1, "Pilot")]);
        episodeProvider.Setup(provider => provider.GetSeriesInfoAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Breaking Bad", "1399", null, null, null, null, null, []));

        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(movieProvider, "tmdb");
        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            [movieProvider.Object]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: new MetadataRequestContext(),
            movieProviders: [movieProvider.Object],
            episodeProviders: [episodeProvider.Object]);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                [episodeProvider.Object]));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "rename", "--path", source,
                    "--pattern", "{n} - {s00e00} - {t}",
                    "--episode-directory", outputRoot,
                    "--media", "episode",
                    "--id-tmdb", "1399",
                    "--config-ignore", "--dry-run", "--json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            var failure = output.Events.OfType<CommandResultEvent>()
                .SelectMany(value => value.Result.EffectiveErrors)
                .FirstOrDefault();
            exitCode.Should().Be(MediaMatchExitCodes.Success, failure ?? "No command error.");
            episodeProvider.Verify(
                provider => provider.GetEpisodesAsync(
                    It.Is<SearchResult>(series => series.Id == 1399),
                    It.IsAny<SortOrder>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
            episodeProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            movieProvider.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            movieProvider.Verify(
                provider => provider.GetMovieInfoAsync(
                    It.IsAny<Movie>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_MediaAndReplaceBefore_PassesRulesToRealPreviewAndSelectedProvider()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_native_replace_before_");
        var outputRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "library")).FullName;
        var source = Path.Combine(root.FullName, "The.Matrixx.1999.mkv");
        await File.WriteAllBytesAsync(source, [0x21, 0x22, 0x23]);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        SetProviderId(provider, "tmdb");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.Is<Movie>(movie => movie.Name == "The Matrix"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "The Matrix",
                1999,
                603,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));
        var excluded = new Mock<IMovieProvider>(MockBehavior.Strict);
        excluded.SetupGet(candidate => candidate.Name).Returns("Excluded");
        SetProviderId(excluded, "excluded");
        var pipeline = new MatchingPipeline([], [provider.Object, excluded.Object]);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var requestContext = new MetadataRequestContext();
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview,
            matchingPipeline: pipeline,
            metadataRequestContext: requestContext,
            movieProviders: [provider.Object, excluded.Object],
            episodeProviders: []);
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog([provider.Object, excluded.Object], []));
        var output = new RecordingConsoleOutput();

        try
        {
            var exitCode = await commandLine.InvokeAsync(
                [
                    "rename", "--path", source, "--pattern", "{fn}",
                    "--movie-directory", outputRoot,
                    "--media", "movie",
                    "--provider", "TMDb",
                    "--replace-before", "Matrixx=Matrix",
                    "--config-ignore", "--dry-run", "--json"
                ],
                output,
                new RejectingInteraction(),
                root.FullName);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            output.Events.OfType<CommandDiffEvent>().Should().ContainSingle()
                .Which.NewPath.Should().Be(Path.Combine(outputRoot, "The.Matrix.1999.mkv"));
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
            Directory.EnumerateFileSystemEntries(outputRoot).Should().BeEmpty();
            provider.Verify(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()),
                Times.Once);
            excluded.Verify(candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
                Times.Never);
            settings.VerifyNoOtherCalls();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, MediaMatchExitCodes.UsageOrConfiguration, "--yes")]
    [InlineData(false, MediaMatchExitCodes.Cancelled, "Cancelled")]
    public async Task ExecuteAsync_ReviewedPlanWithoutApproval_DoesNotMutate(
        bool batch, int expectedExitCode, string expectedMessage)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_plan_");
        var source = Path.Combine(root.FullName, "source.mkv");
        var destination = Path.Combine(root.FullName, "destination.mkv");
        var planPath = Path.Combine(root.FullName, "reviewed-plan.json");
        await File.WriteAllTextAsync(source, "media");
        var checksum = new ChecksumService();
        var reviewedPlans = new ReviewedPlanService(checksum);
        var plan = CreatePlan(source, destination);
        await reviewedPlans.SaveAsync(plan, planPath);
        var organization = new Mock<IFileOrganizationService>();
        var interaction = new Mock<ICommandInteraction>();
        var executor = CreateExecutor(
            Mock.Of<ISettingsRepository>(),
            organization.Object,
            reviewedPlans);
        var output = new RecordingConsoleOutput();

        try
        {
            var result = await executor.ExecuteAsync(
                ReviewedApplyRequest(planPath, confirmed: false, batch: batch),
                CreateContext(root.FullName, output, interaction.Object));

            result.ExitCode.Should().Be(expectedExitCode);
            result.Message.Should().Contain(expectedMessage);
            File.Exists(source).Should().BeTrue();
            File.Exists(destination).Should().BeFalse();
            organization.Verify(
                service => service.ApplyAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            interaction.Verify(
                service => service.ConfirmAsync(
                    It.Is<string>(prompt => prompt.Contains("reviewed-plan.json") &&
                        prompt.Contains("source.mkv -> destination.mkv")),
                    false,
                    It.IsAny<CancellationToken>()),
                batch ? Times.Never() : Times.Once());
            interaction.VerifyNoOtherCalls();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ConsoleAndGuiMutations_SerializeThroughSharedOperationGate()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_shared_mutation_gate_");
        var guiSource = Path.Combine(root.FullName, "gui-source.mkv");
        var guiDestination = Path.Combine(root.FullName, "gui-destination.mkv");
        var consoleSource = Path.Combine(root.FullName, "console-source.mkv");
        var consoleDestination = Path.Combine(root.FullName, "console-destination.mkv");
        var consolePlanPath = Path.Combine(root.FullName, "console-reviewed-plan.json");
        await File.WriteAllTextAsync(guiSource, "gui media");
        await File.WriteAllTextAsync(consoleSource, "console media");
        var checksum = new ChecksumService();
        var reviewedGuard = new ReviewedPlanExecutionGuard(checksum);
        var reviewedPlans = new ReviewedPlanService(checksum, reviewedGuard);
        await reviewedPlans.SaveAsync(CreatePlan(consoleSource, consoleDestination), consolePlanPath);
        using var boundary = new MutationBoundary();
        var firstMoveEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstMove = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var fileSystem = new BlockingFirstMoveFileSystem(
            new PhysicalFileSystem(),
            firstMoveEntered,
            releaseFirstMove);
        var organization = new FileOrganizationService(
            Mock.Of<IRenamePreviewService>(),
            fileSystem,
            reviewedPlanGuard: reviewedGuard,
            mutationBoundary: boundary);
        var executor = CreateExecutor(
            Mock.Of<ISettingsRepository>(),
            organization,
            reviewedPlans);

        try
        {
            var guiTask = Task.Run(
                async () => await organization.ApplyAsync(
                    CreatePlan(guiSource, guiDestination)));
            await firstMoveEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));

            var consoleTask = executor.ExecuteAsync(
                ReviewedApplyRequest(consolePlanPath, confirmed: true, batch: true),
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            await Task.Delay(100);
            consoleTask.IsCompleted.Should().BeFalse(
                "the console mutation must not enter the shared gate while the GUI mutation owns it");

            releaseFirstMove.TrySetResult();
            var guiResults = await guiTask.WaitAsync(TimeSpan.FromSeconds(60));
            var consoleResult = await consoleTask.WaitAsync(TimeSpan.FromSeconds(60));

            guiResults.Should().ContainSingle();
            consoleResult.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            File.Exists(guiSource).Should().BeFalse();
            (await File.ReadAllTextAsync(guiDestination)).Should().Be("gui media");
            File.Exists(consoleSource).Should().BeFalse();
            (await File.ReadAllTextAsync(consoleDestination)).Should().Be("console media");
        }
        finally
        {
            releaseFirstMove.TrySetResult();
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ReviewedPlanYes_AppliesThroughSharedOrganizationService()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_apply_");
        var source = Path.Combine(root.FullName, "source.mkv");
        var destination = Path.Combine(root.FullName, "destination.mkv");
        var planPath = Path.Combine(root.FullName, "reviewed-plan.json");
        await File.WriteAllTextAsync(source, "media");
        var checksum = new ChecksumService();
        var reviewedGuard = new ReviewedPlanExecutionGuard(checksum);
        var reviewedPlans = new ReviewedPlanService(checksum, reviewedGuard);
        var plan = CreatePlan(source, destination);
        await reviewedPlans.SaveAsync(plan, planPath);
        var audit = new RenameAuditLog(root.FullName);
        using var boundary = new MutationBoundary();
        var organization = new FileOrganizationService(
            Mock.Of<IRenamePreviewService>(),
            new PhysicalFileSystem(),
            reviewedPlanGuard: reviewedGuard,
            mutationBoundary: boundary);
        var executor = CreateExecutor(
            Mock.Of<ISettingsRepository>(),
            organization,
            reviewedPlans, auditLog: audit);

        try
        {
            var result = await executor.ExecuteAsync(
                ReviewedApplyRequest(planPath, confirmed: true, batch: true),
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            File.Exists(source).Should().BeFalse();
            (await File.ReadAllTextAsync(destination)).Should().Be("media");
            var record = JsonSerializer.Deserialize<JsonElement>((await File.ReadAllLinesAsync(audit.FilePath)).Single());
            record.GetProperty("batchId").GetGuid().Should().Be(plan.Id);
            record.GetProperty("host").GetString().Should().Be("console");
            record.GetProperty("event").GetString().Should().Be("apply");
            record.GetProperty("items")[0].GetProperty("result").GetString().Should().Be("applied");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Move)]
    public async Task ExecuteAsync_ReviewedEpisodePlan_PreservesLookupIdentityWithoutAnotherLookup(
        RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_apply_counter_");
        var source = Path.Combine(root.FullName, "Breaking.Bad.S01E01.1080p.mkv");
        var outputRoot = Path.Combine(root.FullName, "library");
        var planPath = Path.Combine(root.FullName, "reviewed-plan.json");
        var payload = new byte[] { 0x31, 0x32, 0x33, 0x34 };
        await File.WriteAllBytesAsync(source, payload);
        var provider = new CountingEpisodeProvider();
        var pipeline = new MatchingPipeline([provider], []);
        var preview = new RenamePreviewService(
            pipeline,
            new ScribanExpressionEngine());
        var plan = await preview.PreviewPlanAsync(
            [source],
            "{n} - {s00e00} - {t}{extension}",
            outputRoot,
            action);
        var checksum = new ChecksumService();
        var reviewedGuard = new ReviewedPlanExecutionGuard(checksum);
        var reviewedPlans = new ReviewedPlanService(checksum, reviewedGuard);
        await reviewedPlans.SaveAsync(plan, planPath);
        using var boundary = new MutationBoundary();
        var undo = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(root.FullName, "undo.json"));
        var organization = new FileOrganizationService(
            preview,
            new PhysicalFileSystem(),
            undoJournal: undo,
            reviewedPlanGuard: reviewedGuard,
            mutationBoundary: boundary);
        var executor = CreateExecutor(
            Mock.Of<ISettingsRepository>(),
            organization,
            reviewedPlans,
            previewService: preview,
            matchingPipeline: pipeline,
            movieProviders: [],
            episodeProviders: [provider],
            undoService: undo);

        try
        {
            plan.Items.Should().ContainSingle();
            plan.Items[0].Identity.Should().NotBeNull();
            plan.Items[0].Identity!.Title.Should().Be("Breaking Bad");
            plan.Items[0].Identity!.ProviderId.Should().Be("169");
            plan.Items[0].Identity!.Season.Should().Be(1);
            plan.Items[0].Identity!.EpisodeNumber.Should().Be(1);
            plan.Items[0].Identity!.EpisodeTitle.Should().Be("Pilot");
            provider.SearchCount.Should().BeGreaterThanOrEqualTo(1);
            provider.CacheMissFetchCount.Should().BeGreaterThanOrEqualTo(1);
            var lookupsAfterPreview = provider.SearchCount;
            var fetchesAfterPreview = provider.CacheMissFetchCount;
            var destination = Path.Combine(
                outputRoot,
                "Breaking Bad - S01E01 - Pilot.mkv");
            plan.Items[0].NewPath.Should().Be(destination);
            var sourceHash = await checksum.ComputeAsync(
                source,
                ChecksumAlgorithm.Sha256);

            var result = await executor.ExecuteAsync(
                ReviewedApplyRequest(planPath, confirmed: true, batch: true),
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            provider.SearchCount.Should().Be(lookupsAfterPreview);
            provider.CacheMissFetchCount.Should().Be(fetchesAfterPreview);
            File.Exists(source).Should().Be(action == RenameAction.Copy);
            File.Exists(destination).Should().BeTrue();
            (await checksum.ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256)).Should().Be(sourceHash);
            (await File.ReadAllBytesAsync(destination)).Should().Equal(payload);
            var journal = await undo.GetJournalAsync();
            journal.Should().ContainSingle();
            journal[0].SessionId.Should().Be(plan.Id);
            journal[0].OriginalPath.Should().Be(source);
            journal[0].NewPath.Should().Be(destination);
            journal[0].Action.Should().Be(action);
            journal[0].State.Should().Be(UndoEntryState.Committed);
        }
        finally
        {
            undo.Dispose();
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ReviewedPlanDestinationExists_PreservesBothFiles(bool noOverwrite)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_no_clobber_");
        var source = Path.Combine(root.FullName, "source.mkv");
        var destination = Path.Combine(root.FullName, "destination.mkv");
        var planPath = Path.Combine(root.FullName, "reviewed-plan.json");
        await File.WriteAllTextAsync(source, "source");
        var checksum = new ChecksumService();
        var reviewedGuard = new ReviewedPlanExecutionGuard(checksum);
        var reviewedPlans = new ReviewedPlanService(checksum, reviewedGuard);
        await reviewedPlans.SaveAsync(CreatePlan(source, destination), planPath);
        using var boundary = new MutationBoundary();
        var organization = new FileOrganizationService(
            Mock.Of<IRenamePreviewService>(),
            new PhysicalFileSystem(),
            reviewedPlanGuard: reviewedGuard,
            mutationBoundary: boundary);
        var executor = CreateExecutor(
            Mock.Of<ISettingsRepository>(),
            organization,
            reviewedPlans);

        try
        {
            await File.WriteAllTextAsync(destination, "existing");
            var result = await executor.ExecuteAsync(
                ReviewedApplyRequest(planPath, confirmed: true, batch: true) with { NoOverwrite = noOverwrite },
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Errors.Should().ContainSingle().Which.Should()
                .Contain("Reviewed destination is now occupied");
            (await File.ReadAllTextAsync(source)).Should().Be("source");
            (await File.ReadAllTextAsync(destination)).Should().Be("existing");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_AmbiguousRename_UsesNativeCandidateSelection()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_selection_");
        var source = Path.Combine(root.FullName, "ambiguous.mkv");
        await File.WriteAllTextAsync(source, "media");
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var preview = new AmbiguousPreviewService(source);
        var interaction = new SelectingInteraction("1");
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview);

        try
        {
            var result = await executor.ExecuteAsync(
                new RenameRequest(
                    Paths: ["ambiguous.mkv"],
                    Pattern: "{n} ({y})",
                    MovieFormat: null,
                    EpisodeFormat: null,
                    OutputRoot: root.FullName,
                    MovieOutputRoot: null,
                    EpisodeOutputRoot: null,
                    DryRun: true,
                    Recursive: false,
                    NoCache: false,
                    Preset: null,
                    Mask: null,
                    IgnorePatterns: [],
                    MediaType: null,
                    Action: RenameAction.Move,
                    PostActions: null,
                    SavePlanPath: null,
                    PlanPath: null,
                    Confirmed: false,
                    NoGuess: false,
                    NoOverwrite: true,
                    Lowercase: false,
                    Scene: false,
                    Language: null,
                    ReplacementsBefore: [],
                    ReplacementsAfter: [],
                    ProviderSelection: null,
                    Hits: 10,
                    HitsSpecified: false,
                    Output: new CommandOutputOptions()),
                CreateContext(root.FullName, new RecordingConsoleOutput(), interaction));

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            interaction.SelectionCount.Should().Be(1);
            interaction.Options.Select(option => option.Label).Should().OnlyHaveUniqueItems();
            interaction.Options.Select(option => option.Detail).Should().Equal(
                "tmdb #100 | 2026 | HBO | US",
                "tmdb #200 | 2026 | HBO | US");
            preview.ExactSelectionCount.Should().Be(1);
            File.Exists(source).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_InPlaceSavePlan_MatchesGuiNonNestedDestinationsAcrossParents()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_native_in_place_plan_").FullName;
        var firstDirectory = Directory.CreateDirectory(
            Path.Combine(root, "Show", "Season 04")).FullName;
        var secondDirectory = Directory.CreateDirectory(
            Path.Combine(root, "Show", "Season 03")).FullName;
        var first = Path.Combine(firstDirectory, "Barry.S04E01.mkv");
        var second = Path.Combine(secondDirectory, "Barry.S03E01.mkv");
        var subtitle = Path.Combine(firstDirectory, "Barry.S04E01.en.srt");
        var planPath = Path.Combine(root, "plans", "reviewed.json");
        await File.WriteAllTextAsync(first, "first");
        await File.WriteAllTextAsync(second, "second");
        await File.WriteAllTextAsync(subtitle, "subtitle");
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var reviewedPlans = new ReviewedPlanService(new ChecksumService());
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            reviewedPlans,
            new InPlacePreviewService());
        var output = new RecordingConsoleOutput();

        try
        {
            var result = await executor.ExecuteAsync(
                new RenameRequest(
                    Paths: [root],
                    Pattern: "nested/{n} - {s00e00}",
                    MovieFormat: null,
                    EpisodeFormat: null,
                    OutputRoot: null,
                    MovieOutputRoot: null,
                    EpisodeOutputRoot: null,
                    DryRun: true,
                    Recursive: true,
                    NoCache: false,
                    Preset: null,
                    Mask: null,
                    IgnorePatterns: [],
                    MediaType: "episode",
                    Action: RenameAction.Move,
                    PostActions: null,
                    SavePlanPath: planPath,
                    PlanPath: null,
                    Confirmed: false,
                    NoGuess: false,
                    NoOverwrite: true,
                    Lowercase: false,
                    Scene: false,
                    Language: null,
                    ReplacementsBefore: [],
                    ReplacementsAfter: [],
                    ProviderSelection: null,
                    Hits: 10,
                    HitsSpecified: false,
                    Output: new CommandOutputOptions(Batch: true)),
                CreateContext(root, output));

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            var plan = await reviewedPlans.LoadAsync(planPath);
            plan.OutputRoot.Should().Be(Path.Combine(root, "Show"));
            plan.Items.Should().OnlyContain(item =>
                Path.GetDirectoryName(item.NewPath!) ==
                Path.GetDirectoryName(item.OriginalPath));
            plan.Items.Select(item => item.NewPath).Should().BeEquivalentTo(
                Path.Combine(firstDirectory, "Barry - S04E01.mkv"),
                Path.Combine(secondDirectory, "Barry - S03E01.mkv"),
                Path.Combine(firstDirectory, "Barry - S04E01.en.srt"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ApplicationCommandExecutor CreateExecutor(
        ISettingsRepository settings,
        IFileOrganizationService organization,
        ReviewedPlanService? reviewedPlans = null,
        IRenamePreviewService? previewService = null,
        IMediaAnalysisService? analysisService = null,
        IMatchingPipeline? matchingPipeline = null,
        IMetadataRequestContext? metadataRequestContext = null,
        IReadOnlyList<IMovieProvider>? movieProviders = null,
        IReadOnlyList<IEpisodeProvider>? episodeProviders = null,
        IReadOnlyList<ISubtitleProvider>? subtitleProviders = null,
        IReadOnlyList<IPostProcessAction>? postActions = null,
        IProviderFailureDiagnostics? providerFailureDiagnostics = null,
        IUndoService? undoService = null,
        IRenameAuditLog? auditLog = null,
        IMediaProviderRegistry? providerRegistry = null)
    {
        var detector = new MediaDetector();
        var discovery = new MediaFileDiscovery(new MediaPathFilter());
        var workflow = new ProductionWorkflowSettings(detector);
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var metadataCache = new MetadataCache(
            memoryCache,
            persistentCacheDirectory: Path.Combine(
                Path.GetTempPath(),
                $"mediamatch-console-test-{Guid.NewGuid():N}"));
        return new ApplicationCommandExecutor(
            analysisService ?? Mock.Of<IMediaAnalysisService>(),
            matchingPipeline ?? Mock.Of<IMatchingPipeline>(),
            settings,
            Mock.Of<ILiveSettingsService>(),
            discovery,
            workflow,
            detector,
            previewService ?? Mock.Of<IRenamePreviewService>(),
            organization,
            reviewedPlans ?? new ReviewedPlanService(new ChecksumService()),
            metadataCache,
            movieProviders ?? [],
            episodeProviders ?? [],
            subtitleProviders ?? [],
            metadataRequestContext ?? Mock.Of<IMetadataRequestContext>(),
            postActions,
            providerFailureDiagnostics,
            providerRegistry: providerRegistry,
            undoService: undoService,
            auditLog: auditLog);
    }

    private static CommandExecutionContext CreateContext(
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction? interaction = null,
        CommandOutputOptions? outputOptions = null) =>
        new(
            Guid.NewGuid(),
            workingDirectory,
            outputOptions ?? new CommandOutputOptions(),
            output,
            interaction ?? new RejectingInteraction());

    private static RenameRequest RenameRequestWith(
        bool noGuess = false,
        bool dryRun = false,
        bool hitsSpecified = false,
        CommandOutputOptions? output = null) =>
        new(
            Paths: [],
            Pattern: null,
            MovieFormat: null,
            EpisodeFormat: null,
            OutputRoot: null,
            MovieOutputRoot: null,
            EpisodeOutputRoot: null,
            DryRun: dryRun,
            Recursive: false,
            NoCache: false,
            Preset: null,
            Mask: null,
            IgnorePatterns: [],
            MediaType: null,
            Action: RenameAction.Move,
            PostActions: null,
            SavePlanPath: null,
            PlanPath: null,
            Confirmed: false,
            NoGuess: noGuess,
            NoOverwrite: true,
            Lowercase: false,
            Scene: false,
            Language: null,
            ReplacementsBefore: [],
            ReplacementsAfter: [],
            ProviderSelection: null,
            Hits: 10,
            HitsSpecified: hitsSpecified,
            Output: output ?? new CommandOutputOptions());

    private static RenameRequest ReviewedApplyRequest(
        string planPath,
        bool confirmed,
        bool batch) =>
        new(
            Paths: [],
            Pattern: null,
            MovieFormat: null,
            EpisodeFormat: null,
            OutputRoot: null,
            MovieOutputRoot: null,
            EpisodeOutputRoot: null,
            DryRun: false,
            Recursive: false,
            NoCache: false,
            Preset: null,
            Mask: null,
            IgnorePatterns: [],
            MediaType: null,
            Action: RenameAction.Move,
            PostActions: null,
            SavePlanPath: null,
            PlanPath: planPath,
            Confirmed: confirmed,
            NoGuess: false,
            NoOverwrite: true,
            Lowercase: false,
            Scene: false,
            Language: null,
            ReplacementsBefore: [],
            ReplacementsAfter: [],
            ProviderSelection: null,
            Hits: 10,
            HitsSpecified: false,
            Output: new CommandOutputOptions(Batch: batch));

    private static FileOrganizationPlan CreatePlan(
        string source,
        string destination) =>
        new(
            Guid.NewGuid(),
            Path.GetDirectoryName(destination)!,
            RenameAction.Move,
            [
                new FileOrganizationResult(
                    source,
                    destination,
                    1,
                    MediaType.Movie,
                    [],
                    true)
            ]);

    private sealed class CountingEpisodeProvider : IEpisodeProvider
    {
        public string Name => "Counting TV";

        public int SearchCount { get; private set; }

        public int CacheMissFetchCount { get; private set; }

        public Task<IReadOnlyList<SearchResult>> SearchAsync(
            string query,
            CancellationToken ct = default)
        {
            SearchCount++;
            CacheMissFetchCount++;
            query.Should().Be("Breaking Bad");
            return Task.FromResult<IReadOnlyList<SearchResult>>(
                [new SearchResult("Breaking Bad", 169)]);
        }

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            SearchResult series,
            SortOrder sortOrder = SortOrder.Airdate,
            CancellationToken ct = default)
        {
            CacheMissFetchCount++;
            series.Id.Should().Be(169);
            return Task.FromResult<IReadOnlyList<Episode>>(
                [new Episode(
                    "Breaking Bad",
                    1,
                    1,
                    "Pilot",
                    SeriesId: "169")]);
        }

        public Task<SeriesInfo> GetSeriesInfoAsync(
            SearchResult series,
            CancellationToken ct = default)
        {
            CacheMissFetchCount++;
            series.Id.Should().Be(169);
            return Task.FromResult(new SeriesInfo(
                "Breaking Bad",
                "169",
                null,
                null,
                null,
                null,
                null,
                []));
        }
    }

    private sealed class BlockingFirstMoveFileSystem(
        IFileSystem inner,
        TaskCompletionSource firstMoveEntered,
        TaskCompletionSource releaseFirstMove) : IFileSystem
    {
        private int _moveCount;

        public bool FileExists(string path) => inner.FileExists(path);

        public FileArtifactIdentity? GetFileArtifactIdentity(string path) =>
            inner.GetFileArtifactIdentity(path);

        public void MoveFile(string source, string destination)
        {
            if (Interlocked.Increment(ref _moveCount) == 1)
            {
                firstMoveEntered.TrySetResult();
                releaseFirstMove.Task.GetAwaiter().GetResult();
            }

            inner.MoveFile(source, destination);
        }

        public void CopyFile(string source, string destination) =>
            inner.CopyFile(source, destination);

        public void CreateHardLink(string linkPath, string targetPath) =>
            inner.CreateHardLink(linkPath, targetPath);

        public void CreateSymbolicLink(string linkPath, string targetPath) =>
            inner.CreateSymbolicLink(linkPath, targetPath);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public void DeleteDirectoryIfEmpty(string path) =>
            inner.DeleteDirectoryIfEmpty(path);

        public Task CloneFileAsync(
            string source,
            string destination,
            CancellationToken ct = default) =>
            inner.CloneFileAsync(source, destination, ct);
    }

    private sealed class RecordingConsoleOutput : IConsoleOutput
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

    private sealed class SelectingInteraction(string? selection) : ICommandInteraction
    {
        public int SelectionCount { get; private set; }
        public IReadOnlyList<CommandSelectionOption> Options { get; private set; } = [];

        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Confirmation was not expected.");

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default)
        {
            SelectionCount++;
            Options = options;
            return Task.FromResult<string?>(selection);
        }
    }

    private sealed class InstrumentedInvocationContext(
        MetadataRequestContext inner) :
        IMetadataRequestContext,
        IInvocationSettingsContext
    {
        public AppSettings? Settings => inner.Settings;

        public string? Language => inner.Language;

        public int BeginCount { get; private set; }

        public int DisposeCount { get; private set; }

        public IDisposable BeginSettings(AppSettings settings)
        {
            BeginCount++;
            var innerScope = inner.BeginSettings(settings);
            return new ObservedScope(innerScope, () => DisposeCount++);
        }

        public IDisposable BeginLanguage(string language) =>
            inner.BeginLanguage(language);

        private sealed class ObservedScope(
            IDisposable innerScope,
            Action disposed) : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed)
                    return;
                innerScope.Dispose();
                disposed();
                _disposed = true;
            }
        }
    }

    private sealed class AmbiguousPreviewService(string source)
        : IRenamePreviewService, IMatchSelectionPreviewService
    {
        public int ExactSelectionCount { get; private set; }

        public Task<FileOrganizationPlan> PreviewPlanAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            string outputRoot,
            RenameAction action = RenameAction.Test,
            CancellationToken ct = default)
        {
            var candidates = new[]
            {
                new MatchIdentity(
                    MediaType.Movie,
                    "Same title",
                    2026,
                    null,
                    null,
                    null,
                    "tmdb",
                    "100",
                    Network: "HBO",
                    Country: "US",
                    ProviderKey: "tmdb"),
                new MatchIdentity(
                    MediaType.Movie,
                    "Same title",
                    2026,
                    null,
                    null,
                    null,
                    "tmdb",
                    "200",
                    Network: "HBO",
                    Country: "US",
                    ProviderKey: "tmdb")
            };
            return Task.FromResult(new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                action,
                [
                    new FileOrganizationResult(
                        source,
                        Path.Combine(outputRoot, "ambiguous.mkv"),
                        0.5f,
                        MediaType.Movie,
                        ["Ambiguous."],
                        true,
                        Candidates: candidates)
                ]));
        }

        public Task<IReadOnlyList<FileOrganizationResult>> PreviewAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("PreviewPlanAsync is required.");

        public Task<FileOrganizationResult> PreviewSelectedAsync(
            string filePath,
            MatchSelection selection,
            string renamePattern,
            string outputRoot,
            CancellationToken ct = default)
        {
            ExactSelectionCount++;
            return Task.FromResult(new FileOrganizationResult(
                source,
                Path.Combine(outputRoot, "selected.mkv"),
                1,
                MediaType.Movie,
                [],
                true));
        }
    }

    private sealed class InPlacePreviewService : IRenamePreviewService
    {
        public Task<FileOrganizationPlan> PreviewPlanAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            string outputRoot,
            RenameAction action = RenameAction.Test,
            CancellationToken ct = default)
        {
            var items = filePaths.Select(file =>
                new FileOrganizationResult(
                    file,
                    Path.Combine(
                        outputRoot,
                        "nested",
                        $"Barry - {GetEpisodeName(file)}" +
                        $"{(Path.GetExtension(file).Equals(".srt", StringComparison.OrdinalIgnoreCase) ? ".en" : string.Empty)}" +
                        Path.GetExtension(file)),
                    1,
                    MediaType.TvSeries,
                    [],
                    true)).ToArray();
            return Task.FromResult(new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                action,
                items));
        }

        public Task<IReadOnlyList<FileOrganizationResult>> PreviewAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        private static string GetEpisodeName(string file) =>
            Path.GetFileNameWithoutExtension(file).Contains("S03", StringComparison.Ordinal)
                ? "S03E01"
                : "S04E01";
    }
}
