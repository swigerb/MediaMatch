using FluentAssertions;
using MediaMatch.Application.Detection;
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
using Moq;

namespace MediaMatch.App.Tests.Services;

public sealed class ApplicationCommandExecutorTests
{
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

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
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
    public async Task ExecuteAsync_MatchHits_LimitsCandidateDataWithoutLimitingFiles()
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
                    Output: new CommandOutputOptions(Batch: true)),
                CreateContext(
                    root.FullName,
                    new RecordingConsoleOutput(),
                    outputOptions: new CommandOutputOptions(Batch: true)));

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

    [Theory]
    [InlineData("rename-no-guess")]
    [InlineData("rename-hits")]
    [InlineData("config-ignore-set")]
    public async Task ExecuteAsync_UnsupportedOption_IsRejectedBeforeSideEffects(string scenario)
    {
        var settings = new Mock<ISettingsRepository>(MockBehavior.Strict);
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var executor = CreateExecutor(
            settings.Object,
            Mock.Of<IFileOrganizationService>(),
            previewService: preview.Object);
        var output = scenario == "config-ignore-set"
            ? new CommandOutputOptions(IgnoreConfiguration: true)
            : new CommandOutputOptions();
        CommandRequest request = scenario switch
        {
            "rename-no-guess" => RenameRequestWith(
                noGuess: true,
                dryRun: true,
                output: output),
            "rename-hits" => RenameRequestWith(
                dryRun: true,
                hitsSpecified: true,
                output: output),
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
    public async Task ExecuteAsync_ReviewedPlanBatchWithoutYes_DoesNotMutate()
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
                ReviewedApplyRequest(planPath, confirmed: false, batch: true),
                CreateContext(root.FullName, output, interaction.Object));

            result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            result.Message.Should().Contain("--yes");
            File.Exists(source).Should().BeTrue();
            File.Exists(destination).Should().BeFalse();
            organization.Verify(
                service => service.ApplyAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            interaction.Verify(
                service => service.ConfirmAsync(
                    It.IsAny<string>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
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
            var result = await executor.ExecuteAsync(
                ReviewedApplyRequest(planPath, confirmed: true, batch: true),
                CreateContext(root.FullName, new RecordingConsoleOutput()));

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
            File.Exists(source).Should().BeFalse();
            (await File.ReadAllTextAsync(destination)).Should().Be("media");
        }
        finally
        {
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
            preview.ExactSelectionCount.Should().Be(1);
            File.Exists(source).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static ApplicationCommandExecutor CreateExecutor(
        ISettingsRepository settings,
        IFileOrganizationService organization,
        ReviewedPlanService? reviewedPlans = null,
        IRenamePreviewService? previewService = null,
        IMediaAnalysisService? analysisService = null,
        IMatchingPipeline? matchingPipeline = null,
        IMetadataRequestContext? metadataRequestContext = null)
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
            Array.Empty<IMovieProvider>(),
            Array.Empty<IEpisodeProvider>(),
            Array.Empty<ISubtitleProvider>(),
            metadataRequestContext ?? Mock.Of<IMetadataRequestContext>());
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

    private sealed class SelectingInteraction(string selection) : ICommandInteraction
    {
        public int SelectionCount { get; private set; }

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
            return Task.FromResult<string?>(selection);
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
                    "Choice One",
                    2026,
                    null,
                    null,
                    null,
                    "tmdb",
                    "100"),
                new MatchIdentity(
                    MediaType.Movie,
                    "Choice Two",
                    2026,
                    null,
                    null,
                    null,
                    "tmdb",
                    "200")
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
}
