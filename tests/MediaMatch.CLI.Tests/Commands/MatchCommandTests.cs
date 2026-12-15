using System.Net;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Commands;
using MediaMatch.CLI.Infrastructure;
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
