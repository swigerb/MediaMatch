using System.Net;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Metadata;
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
using MediaMatch.Infrastructure.Providers;
using Moq;

namespace MediaMatch.CLI.Tests.Commands;

[Collection("MediaMatch console output")]
public sealed class MatchCommandTests
{
    private static void SetTmdbIdentity(Mock<IMovieProvider> provider) =>
        provider.As<IProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns("tmdb");

    [Fact]
    public void Validate_EmptyPath_ReturnsError()
    {
        var settings = new MatchSettings();

        var result = settings.Validate();

        result.Successful.Should().BeFalse();
        result.Message.Should().Contain("--path is required");
    }

    [Fact]
    public void Validate_NonexistentPath_ReturnsError()
    {
        var settings = new MatchSettings { Paths = [@"C:\__nonexistent_path_12345__"] };

        var result = settings.Validate();

        result.Successful.Should().BeFalse();
        result.Message.Should().Contain("Path not found");
    }

    [Fact]
    public void Validate_ExistingDirectory_ReturnsSuccess()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_test_");
        try
        {
            var settings = new MatchSettings { Paths = [tempDir.FullName] };

            var result = settings.Validate();

            result.Successful.Should().BeTrue();
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void DefaultFormat_IsTable()
    {
        var settings = new MatchSettings { Paths = ["dummy"] };

        settings.Format.Should().Be("table");
    }

    [Fact]
    public void DefaultRecursive_IsFalse()
    {
        var settings = new MatchSettings { Paths = ["dummy"] };

        settings.Recursive.Should().BeFalse();
    }

    [Fact]
    public void Validate_ProviderWithoutSelection_AllowsRestrictedSearch()
    {
        var settings = new MatchSettings
        {
            Paths = [Directory.GetCurrentDirectory()],
            Provider = "TMDb"
        };

        settings.Validate().Successful.Should().BeTrue();
        settings.CreateSelection()!.IsProviderOnly.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ProviderId_BypassesSearch()
    {
        var file = Path.Combine(
            Directory.CreateTempSubdirectory("mediamatch_cli_exact_").FullName,
            "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "source");
        try
        {
            var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
            provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
            SetTmdbIdentity(provider);
            provider
                .Setup(candidate => candidate.GetMovieInfoAsync(
                    It.Is<Movie>(movie => movie.TmdbId == 42),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(MovieInfo(new Movie("Dune", 2021, TmdbId: 42)));
            var command = CreateCommand(new MatchingPipeline([], [provider.Object]));
            var exitCode = await command.ExecuteAsync(
                null!,
                new MatchSettings
                {
                    Paths = [file],
                    Format = "json",
                    Provider = "TMDb",
                    ProviderId = "42"
                },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.Success);
            provider.Verify(
                candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_ServiceNotResponding_WarnsWithoutFailing(bool isDown)
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_cli_skipped_");
        var file = Path.Combine(directory.FullName, "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "source");
        var originalOut = Console.Out;
        try
        {
            var diagnostics = new ProviderFailureDiagnostics();
            var provider = new Mock<IMovieProvider>();
            provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
            provider.Setup(candidate => candidate.SearchAsync(
                    It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    if (isDown)
                        diagnostics.RecordSkipped("TMDB");
                    return [];
                });
            var command = CreateCommand(
                new MatchingPipeline([], [provider.Object], failureDiagnostics: diagnostics),
                diagnostics);
            using var stdout = new StringWriter();
            Console.SetOut(stdout);

            var exitCode = await command.ExecuteAsync(
                null!,
                new MatchSettings { Paths = [file], Format = "json" },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.Success);
            using var document = JsonDocument.Parse(stdout.ToString());
            document.RootElement.GetProperty("status").GetString().Should().Be("success");
            document.RootElement.TryGetProperty("warnings", out var warnings).Should().Be(isDown);
            if (isDown)
            {
                warnings.EnumerateArray().Select(warning => warning.GetString()).Should().Equal(
                    "Skipped TMDB because it is not responding. Try again in a few minutes to include it.");
            }
        }
        finally
        {
            Console.SetOut(originalOut);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_CandidateTwo_ResolvesSecondCandidate()
    {
        var file = Path.Combine(
            Directory.CreateTempSubdirectory("mediamatch_cli_candidate_").FullName,
            "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "source");
        try
        {
            var first = new Movie("Dune", 2021, TmdbId: 1);
            var second = new Movie("Dune", 2021, TmdbId: 2);
            var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
            provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
            SetTmdbIdentity(provider);
            provider
                .Setup(candidate => candidate.SearchAsync(
                    "Dune",
                    2021,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([first, second]);
            provider
                .Setup(candidate => candidate.GetMovieInfoAsync(
                    second,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(MovieInfo(second));
            var command = CreateCommand(new MatchingPipeline([], [provider.Object]));

            var exitCode = await command.ExecuteAsync(
                null!,
                new MatchSettings
                {
                    Paths = [file],
                    Format = "json",
                    Provider = "TMDb",
                    CandidateIndex = 2
                },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.Success);
            provider.Verify(
                candidate => candidate.SearchAsync(
                    "Dune",
                    2021,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            provider.Verify(
                candidate => candidate.GetMovieInfoAsync(
                    second,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            provider.Verify(
                candidate => candidate.GetMovieInfoAsync(
                    first,
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_NotConfiguredResolution_EmitsErrorAndExitTwo()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_cli_not_configured_");
        var file = Path.Combine(directory.FullName, "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "source");
        var originalOut = Console.Out;
        try
        {
            var analysis = new Mock<IMediaAnalysisService>();
            analysis.Setup(service => service.AnalyzeAsync(
                    file,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MediaAnalysisResult(
                    file, MediaType.Movie, 1, "Dune", null, null, 2021, null, null, null));
            var pipeline = new Mock<IMatchingPipeline>();
            pipeline.Setup(service => service.ProcessAsync(
                    file,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(MatchResult.NoMatch(
                    MediaType.Movie,
                    MetadataResolutionStatus.NotConfigured,
                    "tmdb"));
            var command = new MatchCommand(analysis.Object, pipeline.Object);
            using var stdout = new StringWriter();
            Console.SetOut(stdout);

            var exitCode = await command.ExecuteAsync(
                null!,
                new MatchSettings
                {
                    Paths = [file],
                    Format = "json"
                },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
            using var document = JsonDocument.Parse(stdout.ToString());
            document.RootElement.GetProperty("status").GetString().Should().Be("error");
            document.RootElement.GetProperty("errors")
                .EnumerateArray()
                .Select(element => element.GetString())
                .Should().Contain("Provider 'tmdb' is not configured.");
        }
        finally
        {
            Console.SetOut(originalOut);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_MatchPinnedConfiguredTvMazeOrganicMiss_IsSuccessWithoutErrors()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_cli_tvmaze_miss_");
        var file = Path.Combine(directory.FullName, "Example.Show.S01E02.mkv");
        await File.WriteAllTextAsync(file, "synthetic");
        var originalOut = Console.Out;

        try
        {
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

            var episodeAdapter = new Mock<IEpisodeProvider>(MockBehavior.Strict);
            episodeAdapter.SetupGet(provider => provider.Name).Returns("TVmaze");
            episodeAdapter.As<IProviderIdentity>()
                .SetupGet(provider => provider.ProviderId).Returns("tvmaze");
            episodeAdapter.As<IConfiguredMetadataProvider>()
                .SetupGet(provider => provider.IsConfigured).Returns(true);

            var diagnostics = new Mock<IProviderFailureDiagnostics>();
            var scope = new Mock<IProviderFailureScope>();
            scope.Setup(candidate => candidate.Failures).Returns([]);
            diagnostics.Setup(candidate => candidate.BeginScope())
                .Returns(scope.Object);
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
            var analysis = new Mock<IMediaAnalysisService>();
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
            var command = new MatchCommand(
                analysis.Object,
                pipeline,
                new AppSettings(),
                failureDiagnostics: diagnostics.Object);
            using var stdout = new StringWriter();
            Console.SetOut(stdout);

            var exitCode = await command.ExecuteAsync(
                null!,
                new MatchSettings
                {
                    Paths = [file],
                    Format = "json",
                    ProviderSelection = new ProviderSelectionOptions(
                        Provider: null,
                        MovieProvider: null,
                        EpisodeProvider: "tvmaze",
                        ProviderId: null,
                        ImdbId: null,
                        TmdbId: null,
                        TvdbId: null,
                        TvmazeId: null,
                        CandidateIndex: null),
                    ProviderMediaType = MediaType.TvSeries
                },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.Success);
            var outputText = stdout.ToString();
            var jsonStart = outputText.IndexOf('{');
            var jsonEnd = outputText.LastIndexOf('}') + 1;
            using var document = JsonDocument.Parse(outputText[jsonStart..jsonEnd]);
            document.RootElement.GetProperty("status").GetString().Should().Be("success");
            document.RootElement.GetProperty("errors").EnumerateArray().Should().BeEmpty();
            diagnostics.Verify(
                candidate => candidate.Record(It.IsAny<ProviderFailure>()),
                Times.Never);
            unified.Verify(
                candidate => candidate.SearchAsync(
                    It.Is<MediaSearchQuery>(query => query.Kind == MediaKinds.TvEpisode),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            episodeAdapter.Verify(
                candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            Console.SetOut(originalOut);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_RenamePinnedConfiguredTvMazeOrganicMiss_DryRunIsSuccessWithoutErrors()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_cli_tvmaze_rename_miss_");
        var file = Path.Combine(directory.FullName, "Example.Show.S01E02.mkv");
        await File.WriteAllTextAsync(file, "synthetic");
        var originalOut = Console.Out;

        try
        {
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

            var episodeAdapter = new Mock<IEpisodeProvider>(MockBehavior.Strict);
            episodeAdapter.SetupGet(provider => provider.Name).Returns("TVmaze");
            episodeAdapter.As<IProviderIdentity>()
                .SetupGet(provider => provider.ProviderId).Returns("tvmaze");
            episodeAdapter.As<IConfiguredMetadataProvider>()
                .SetupGet(provider => provider.IsConfigured).Returns(true);

            var diagnostics = new ProviderFailureDiagnostics();
            var registry = new MediaProviderRegistry([unified.Object]);
            var resolver = new TieredMetadataResolver(
                registry,
                Mock.Of<IResolvedIdentityCache>(),
                [],
                failureDiagnostics: diagnostics);
            var pipeline = new MatchingPipeline(
                [episodeAdapter.Object],
                [],
                providerRegistry: registry,
                tieredResolver: resolver);
            var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
            var optionsPreview = preview.As<IOptionsRenamePreviewService>();
            optionsPreview
                .Setup(candidate => candidate.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<RenameAction>(),
                    It.IsAny<MatchingOptions>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (
                    IReadOnlyList<string> files,
                    string renamePattern,
                    string outputRoot,
                    RenameAction action,
                    MatchingOptions options,
                    CancellationToken ct) =>
                {
                    await pipeline.ProcessAsync(
                        files[0],
                        MatchSelection.ForProvider("tvmaze", MediaType.TvSeries),
                        ct);
                    return new FileOrganizationPlan(
                        Guid.NewGuid(),
                        outputRoot,
                        action,
                        [
                            new FileOrganizationResult(
                                files[0],
                                Path.Combine(outputRoot, "Example.Show.S01E02.mkv"),
                                0,
                                MediaType.TvSeries,
                                [],
                                true)
                        ]);
                });
            var checksum = new Mock<IChecksumService>();
            var guard = new ReviewedPlanExecutionGuard(checksum.Object);
            var reviewedPlans = new ReviewedPlanService(checksum.Object, guard);
            var command = new RenameCommand(
                preview.Object,
                Mock.Of<IFileOrganizationService>(),
                new PostProcessPipeline([]),
                reviewedPlans,
                new MediaDetector(),
                [],
                new AppSettings(),
                failureDiagnostics: diagnostics);
            using var stdout = new StringWriter();
            Console.SetOut(stdout);

            var exitCode = await command.ExecuteAsync(
                null!,
                new MediaMatch.CLI.Commands.RenameSettings
                {
                    Paths = [file],
                    Output = directory.FullName,
                    DryRun = true,
                    Format = "json",
                    ProviderMediaType = MediaType.TvSeries,
                    ProviderSelection = new ProviderSelectionOptions(
                        Provider: null,
                        MovieProvider: null,
                        EpisodeProvider: "tvmaze",
                        ProviderId: null,
                        ImdbId: null,
                        TmdbId: null,
                        TvdbId: null,
                        TvmazeId: null,
                        CandidateIndex: null)
                },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.Success);
            var outputText = stdout.ToString();
            var jsonStart = outputText.IndexOf('{');
            var jsonEnd = outputText.LastIndexOf('}') + 1;
            using var document = JsonDocument.Parse(outputText[jsonStart..jsonEnd]);
            document.RootElement.GetProperty("status").GetString().Should().Be("success");
            document.RootElement.GetProperty("errors").EnumerateArray().Should().BeEmpty();
            diagnostics.CurrentFailures.Should().BeEmpty();
            unified.Verify(
                candidate => candidate.SearchAsync(
                    It.Is<MediaSearchQuery>(query => query.Kind == MediaKinds.TvEpisode),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
        }
        finally
        {
            Console.SetOut(originalOut);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ProviderAuthenticationFailure_EmitsJsonErrorAndExitTwo()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_cli_auth_");
        var file = Path.Combine(directory.FullName, "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "source");
        var originalOut = Console.Out;
        try
        {
            var diagnostics = new ProviderFailureDiagnostics();
            var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
            provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
            SetTmdbIdentity(provider);
            provider
                .Setup(candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .Callback(() => diagnostics.RecordAuthenticationFailure(
                    "TMDb",
                    HttpStatusCode.Unauthorized,
                    "tmdb_api_key"))
                .ReturnsAsync([]);
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var command = CreateCommand(
                pipeline,
                diagnostics);
            using var stdout = new StringWriter();
            Console.SetOut(stdout);

            var exitCode = await command.ExecuteAsync(
                null!,
                new MatchSettings
                {
                    Paths = [file],
                    Format = "json"
                },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
            var outputText = stdout.ToString();
            var jsonEnd = outputText.LastIndexOf('}') + 1;
            using var document = JsonDocument.Parse(outputText[..jsonEnd]);
            document.RootElement.GetProperty("status").GetString().Should().Be("error");
            document.RootElement.GetProperty("exitCode").GetInt32()
                .Should().Be(CliExitCodes.UsageOrConfiguration);
            document.RootElement.GetProperty("errors")
                .EnumerateArray()
                .Select(element => element.GetString())
                .Should()
                .Contain("TMDb rejected the configured API key (HTTP 401). Update tmdb_api_key.");
        }
        finally
        {
            Console.SetOut(originalOut);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_OpenSubtitlesForbidden_EmitsJsonErrorAndExitTwo()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_cli_opensubtitles_auth_");
        var file = Path.Combine(directory.FullName, "Dune.2021.mkv");
        await File.WriteAllTextAsync(file, "source");
        var originalOut = Console.Out;
        try
        {
            var diagnostics = new ProviderFailureDiagnostics();
            var provider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
            provider.SetupGet(candidate => candidate.Name).Returns("OpenSubtitles");
            provider.SetupGet(candidate => candidate.IsAvailable).Returns(true);
            provider
                .Setup(candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    "en",
                    It.IsAny<CancellationToken>()))
                .Callback(() => diagnostics.RecordAuthenticationFailure(
                    "OpenSubtitles",
                    HttpStatusCode.Forbidden,
                    "opensubtitles_api_key"))
                .ReturnsAsync([]);
            var command = new SubtitleCommand([provider.Object], diagnostics);
            using var stdout = new StringWriter();
            Console.SetOut(stdout);

            var exitCode = await command.ExecuteAsync(
                null!,
                new SubtitleSettings
                {
                    Path = file,
                    Language = "en",
                    Format = "json"
                },
                CancellationToken.None);

            exitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
            using var document = JsonDocument.Parse(stdout.ToString());
            document.RootElement.GetProperty("status").GetString().Should().Be("error");
            document.RootElement.GetProperty("exitCode").GetInt32()
                .Should().Be(CliExitCodes.UsageOrConfiguration);
            document.RootElement.GetProperty("errors").EnumerateArray()
                .Select(element => element.GetString())
                .Should().Contain(
                    "OpenSubtitles rejected the configured API key (HTTP 403). Update opensubtitles_api_key.");
        }
        finally
        {
            Console.SetOut(originalOut);
            directory.Delete(recursive: true);
        }
    }

    private static MatchCommand CreateCommand(
        MatchingPipeline pipeline,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        var analysis = new Mock<IMediaAnalysisService>();
        analysis
            .Setup(service => service.AnalyzeAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, CancellationToken _) => new MediaAnalysisResult(
                path,
                MediaType.Movie,
                1,
                "Dune",
                null,
                null,
                2021,
                null,
                null,
                null));
        return new MatchCommand(
            analysis.Object,
            pipeline,
            new AppSettings(),
            cache: null,
            failureDiagnostics);
    }

    private static MovieInfo MovieInfo(Movie movie) =>
        new(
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
            []);
}
