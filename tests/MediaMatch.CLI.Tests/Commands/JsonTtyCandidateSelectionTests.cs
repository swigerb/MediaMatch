using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Commands;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MediaMatch.CLI.Tests.Commands;

[Collection("MediaMatch console output")]
public sealed class JsonTtyCandidateSelectionTests
{
    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    public async Task JsonAmbiguousCandidates_DoNotPromptAndWriteOneEnvelope(string command)
    {
        using var fixture = new JsonSelectionFixture();
        var interaction = new RecordingCommandInteraction();
        var originalOut = Console.Out;
        var stdout = new StringWriter(new StringBuilder());

        try
        {
            Console.SetOut(stdout);
            var arguments = fixture.Arguments(command, "json");
            var exitCode = await fixture.InvokeAsync(arguments, interaction);
            var text = stdout.ToString();
            using var document = JsonDocument.Parse(text);
            document.RootElement.GetProperty("command").GetString().Should().Be(command);

            if (command == "rename")
            {
                exitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
                document.RootElement.GetProperty("status").GetString()
                    .Should().BeOneOf("error", "partial");
                document.RootElement.GetProperty("exitCode").GetInt32()
                    .Should().Be(MediaMatchExitCodes.OperationalFailure);
            }
            else
            {
                exitCode.Should().Be(MediaMatchExitCodes.Success);
                document.RootElement.GetProperty("status").GetString().Should().Be("success");
                document.RootElement.GetProperty("exitCode").GetInt32()
                    .Should().Be(MediaMatchExitCodes.Success);
            }
            interaction.SelectCount.Should().Be(0);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    public async Task TableAmbiguousCandidates_PromptExactlyOnce(string command)
    {
        using var fixture = new JsonSelectionFixture();
        var interaction = new RecordingCommandInteraction();
        var exitCode = await fixture.InvokeAsync(
            fixture.Arguments(command, "table"),
            interaction);

        if (command == "rename")
        {
            exitCode.Should().Be(MediaMatchExitCodes.Success);
            fixture.SelectedRenameIdentity.Should().NotBeNull();
            fixture.SelectedRenameIdentity!.Year.Should().Be(1984);
        }
        else
        {
            exitCode.Should().Be(MediaMatchExitCodes.Success);
        }
        interaction.SelectCount.Should().Be(1);
    }

    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    public async Task BatchAmbiguousCandidates_DoNotPrompt(string command)
    {
        using var fixture = new JsonSelectionFixture();
        var interaction = new RecordingCommandInteraction();

        var arguments = fixture.Arguments(command, "json");
        arguments.Add("--batch");
        var exitCode = await fixture.InvokeAsync(arguments, interaction);
        if (command == "rename")
            exitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        else
            exitCode.Should().Be(MediaMatchExitCodes.Success);
        interaction.SelectCount.Should().Be(0);
    }

    [Fact]
    public async Task ReviewedPlanBatchWithoutYes_ReturnsUsageAndDoesNotMutate()
    {
        using var fixture = new JsonSelectionFixture();
        var interaction = new RecordingCommandInteraction();
        var planPath = Path.Combine(fixture.Root, "reviewed-plan.json");
        var originalOut = Console.Out;
        var stdout = new StringWriter(new StringBuilder());
        var sourceBytes = await File.ReadAllBytesAsync(fixture.Source);

        try
        {
            Console.SetOut(stdout);
            var exitCode = await fixture.InvokeAsync(
                [
                    "rename",
                    "--plan",
                    planPath,
                    "--batch",
                    "--format",
                    "json"
                ],
                interaction);

            exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            interaction.SelectCount.Should().Be(0);
            var text = stdout.ToString();
            using var document = JsonDocument.Parse(text);
            var envelope = document.RootElement;
            envelope.GetProperty("exitCode").GetInt32()
                .Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
            envelope.GetProperty("errors").EnumerateArray()
                .Select(error => error.GetString())
                .Should().Contain(message =>
                    message!.Contains("requires --yes", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        (await File.ReadAllBytesAsync(fixture.Source)).Should().Equal(sourceBytes);
        File.Exists(planPath).Should().BeFalse();
    }

    [Fact]
    public async Task MatchNoCandidate_WritesCandidatesArrayNotNull()
    {
        using var fixture = new JsonSelectionFixture();
        var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
        analysis.Setup(service => service.AnalyzeAsync(
                fixture.Source,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaAnalysisResult(
                fixture.Source,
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
                fixture.Source,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(MatchResult.NoMatch(MediaType.Movie));

        var originalOut = Console.Out;
        var stdout = new StringWriter(new StringBuilder());
        try
        {
            Console.SetOut(stdout);
            var command = new MatchCommand(
                analysis.Object,
                pipeline.Object,
                new AppSettings());
            var exitCode = await command.ExecuteAsync(
                null,
                new MatchSettings
                {
                    Paths = [fixture.Source],
                    Format = "json",
                    LookupMetadata = true,
                    Hits = 10,
                    Interaction = new RecordingCommandInteraction()
                },
                CancellationToken.None);

            exitCode.Should().Be(MediaMatchExitCodes.Success);
            using var document = JsonDocument.Parse(stdout.ToString());
            var candidates = document.RootElement
                .GetProperty("items")
                .EnumerateArray()
                .Single()
                .GetProperty("candidates");
            candidates.ValueKind.Should().Be(JsonValueKind.Array);
            candidates.GetArrayLength().Should().Be(0);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    private sealed class JsonSelectionFixture : IDisposable
    {
        private readonly string _root;

        public JsonSelectionFixture()
        {
            _root = Directory.CreateTempSubdirectory("mediamatch_json_selection_").FullName;
            Source = Path.Combine(_root, "Dune.2021.mkv");
            File.WriteAllBytes(Source, [0x4d, 0x45, 0x44, 0x49, 0x41]);
        }

        public string Source { get; }

        public string Root => _root;

        public MatchIdentity? SelectedRenameIdentity { get; private set; }

        public List<string> Arguments(string command, string format)
        {
            var arguments = new List<string>
            {
                command,
                "--path",
                Source,
                "--format",
                format
            };
            if (command == "rename")
                arguments.AddRange(["--dry-run"]);
            return arguments;
        }

        public async Task<int> InvokeAsync(
            IReadOnlyList<string> arguments,
            ICommandInteraction interaction)
        {
            var settingsDirectory = Path.Combine(_root, "settings");
            var logDirectory = Path.Combine(_root, "logs");
            var services = await CliComposition.BuildServicesAsync(
                new CliPaths(settingsDirectory, logDirectory),
                workingDirectory: _root);

            var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
            movieProvider.SetupGet(provider => provider.Name).Returns("TMDb");
            movieProvider.As<IMetadataProviderIdentity>()
                .SetupGet(provider => provider.ProviderId)
                .Returns("tmdb");
            movieProvider.Setup(provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new Movie("Dune", 1984, TmdbId: 841),
                    new Movie("Dune", 2021, TmdbId: 438631)
                ]);
            movieProvider.Setup(provider => provider.GetMovieInfoAsync(
                    It.IsAny<Movie>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((Movie movie, CancellationToken _) => new MovieInfo(
                    movie.Name,
                    movie.Year,
                    movie.TmdbId,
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

            var analysis = new Mock<IMediaAnalysisService>(MockBehavior.Strict);
            analysis.Setup(service => service.AnalyzeAsync(
                    Source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MediaAnalysisResult(
                    Source,
                    MediaType.Movie,
                    1,
                    "Dune",
                    null,
                    null,
                    2021,
                    null,
                    null,
                    null));

            var pipeline = new AmbiguousMatchingPipeline();
            var preview = new AmbiguousRenamePreview();

            services.AddSingleton<IMatchingPipeline>(pipeline);
            services.AddSingleton<IRenamePreviewService>(preview);
            services.AddSingleton<IMediaAnalysisService>(analysis.Object);
            await using var provider = services.BuildServiceProvider();
            var catalog = new RegisteredDataSourceCatalog(
                [movieProvider.Object],
                []);
            var commandLine = new MediaMatchCommandLine(
                new CliCommandExecutor(provider),
                catalog);
            var json = arguments.Any(argument =>
                argument.Equals("--format", StringComparison.OrdinalIgnoreCase)
                || argument.Equals("--json", StringComparison.OrdinalIgnoreCase));
            var exitCode = await commandLine.InvokeAsync(
                arguments,
                new CliConsoleOutput(json),
                interaction,
                _root);
            SelectedRenameIdentity = preview.SelectedIdentity;
            return exitCode;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class RecordingCommandInteraction : ICommandInteraction
    {
        public int SelectCount { get; private set; }

        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default)
        {
            SelectCount++;
            return Task.FromResult<string?>(
                options.Count == 0 ? null : options[0].Value);
        }
    }

    private sealed class AmbiguousMatchingPipeline :
        IMatchingPipeline,
        IOptionsMatchingPipeline,
        IExactMatchingPipeline
    {
        private static readonly IReadOnlyList<MatchIdentity> Candidates =
        [
            new MatchIdentity(
                MediaType.Movie,
                "Dune",
                1984,
                null,
                null,
                null,
                "TMDb",
                "841",
                Confidence: 0.90f,
                ProviderKey: "tmdb"),
            new MatchIdentity(
                MediaType.Movie,
                "Dune",
                2021,
                null,
                null,
                null,
                "TMDb",
                "438631",
                Confidence: 0.90f,
                ProviderKey: "tmdb")
        ];

        public Task<MatchResult> ProcessAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult(Ambiguous());

        public Task<IReadOnlyList<MatchResult>> ProcessBatchAsync(
            IReadOnlyList<string> filePaths,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MatchResult>>(
                filePaths.Select(_ => Ambiguous()).ToArray());

        public Task<IReadOnlyList<MatchResult>> ProcessBatchAsync(
            IReadOnlyList<string> filePaths,
            string datasource,
            CancellationToken ct = default) =>
            ProcessBatchAsync(filePaths, ct);

        public Task<MatchResult> ProcessAsync(
            string filePath,
            MatchingOptions options,
            CancellationToken ct = default) =>
            Task.FromResult(
                options.Selection is null ? Ambiguous() : Resolved());

        public Task<IReadOnlyList<MatchResult>> ProcessBatchAsync(
            IReadOnlyList<string> filePaths,
            MatchingOptions options,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MatchResult>>(
                filePaths.Select(_ => Resolved()).ToArray());

        public Task<MatchResult> ProcessAsync(
            string filePath,
            MatchSelection selection,
            CancellationToken ct = default) =>
            Task.FromResult(Resolved());

        public IReadOnlyList<string> GetExactIdProviderNames(
            MediaType mediaType) =>
            ["tmdb"];

        private static MatchResult Ambiguous() =>
            new(
                MediaType.Movie,
                0.90f,
                "TMDb",
                Candidates: Candidates);

        private static MatchResult Resolved() =>
            new(
                MediaType.Movie,
                0.95f,
                "TMDb",
                Movie: new Movie("Dune", 2021, TmdbId: 438631));
    }

    private sealed class AmbiguousRenamePreview :
        IRenamePreviewService,
        IOptionsRenamePreviewService,
        IMatchSelectionPreviewService
    {
        public MatchIdentity? SelectedIdentity { get; private set; }

        private static readonly IReadOnlyList<MatchIdentity> Candidates =
        [
            new MatchIdentity(
                MediaType.Movie,
                "Dune",
                1984,
                null,
                null,
                null,
                "TMDb",
                "841",
                Confidence: 0.90f,
                ProviderKey: "tmdb"),
            new MatchIdentity(
                MediaType.Movie,
                "Dune",
                2021,
                null,
                null,
                null,
                "TMDb",
                "438631",
                Confidence: 0.90f,
                ProviderKey: "tmdb")
        ];

        public Task<FileOrganizationPlan> PreviewPlanAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            string outputRoot,
            RenameAction action,
            CancellationToken ct = default) =>
            Task.FromResult(CreatePlan(filePaths, outputRoot, action));

        public Task<IReadOnlyList<FileOrganizationResult>> PreviewAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FileOrganizationResult>>(
                CreatePlan(filePaths, string.Empty, RenameAction.Test).Items);

        public Task<FileOrganizationPlan> PreviewPlanAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            string outputRoot,
            RenameAction action,
            MatchingOptions options,
            CancellationToken ct = default) =>
            Task.FromResult(
                options.Selection is null
                    ? CreatePlan(filePaths, outputRoot, action)
                    : CreateResolvedPlan(filePaths, outputRoot, action, options.Selection));

        public Task<FileOrganizationResult> PreviewSelectedAsync(
            string filePath,
            MatchSelection selection,
            string renamePattern,
            string outputRoot,
            CancellationToken ct = default)
        {
            var identity = selection.ProviderId == "841"
                ? Candidates[0]
                : Candidates[1];
            SelectedIdentity = identity;
            var destinationName = identity.Year == 1984
                ? "Dune (1984).mkv"
                : "Dune (2021).mkv";
            return Task.FromResult(new FileOrganizationResult(
                filePath,
                Path.Combine(outputRoot, destinationName),
                0.95f,
                MediaType.Movie,
                [],
                Success: true,
                Identity: identity));
        }

        private static FileOrganizationPlan CreatePlan(
            IReadOnlyList<string> filePaths,
            string outputRoot,
            RenameAction action)
        {
            var items = filePaths
                .Select(file => new FileOrganizationResult(
                    file,
                    null,
                    0.90f,
                    MediaType.Movie,
                    ["Multiple candidates require an explicit selection."],
                    Success: false,
                    Candidates: Candidates))
                .ToArray();
            return new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                action,
                items);
        }

        private FileOrganizationPlan CreateResolvedPlan(
            IReadOnlyList<string> filePaths,
            string outputRoot,
            RenameAction action,
            MatchSelection selection)
        {
            var identity = selection.ProviderId == "841"
                ? Candidates[0]
                : Candidates[1];
            SelectedIdentity = identity;
            var destinationName = identity.Year == 1984
                ? "Dune (1984).mkv"
                : "Dune (2021).mkv";
            var items = filePaths
                .Select(file => new FileOrganizationResult(
                    file,
                    Path.Combine(outputRoot, destinationName),
                    0.95f,
                    MediaType.Movie,
                    [],
                    Success: true,
                    Identity: identity))
                .ToArray();
            return new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                action,
                items);
        }
    }
}

[CollectionDefinition("MediaMatch console output", DisableParallelization = true)]
public sealed class MediaMatchConsoleOutputCollection
{
}
