using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class NearMatchIdentityCorpusTests
{
    private static IReadOnlyList<NearMatchCase> Cases { get; } =
    [
        new(
            "movie-positive-punctuation",
            "Ocean's.Eleven.2001.1080p.mkv",
            MediaKind.Movie,
            "Ocean's Eleven",
            2001,
            ExpectedOutcome.PositiveApplyReady,
            ExpectedDestination: "Ocean's Eleven (2001).mkv"),
        new(
            "movie-positive-article-and-year",
            "The.Godfather.Part.II.1974.BluRay.mkv",
            MediaKind.Movie,
            "The Godfather Part II",
            1974,
            ExpectedOutcome.PositiveApplyReady,
            ExpectedDestination: "The Godfather Part II (1974).mkv"),
        new(
            "movie-negative-near-title",
            "Toy.Story.2.1999.mkv",
            MediaKind.Movie,
            "Toy Story",
            1999,
            ExpectedOutcome.NegativeRejected),
        new(
            "movie-negative-remake-year-mismatch",
            "The.Fly.1986.mkv",
            MediaKind.Movie,
            "The Fly",
            1958,
            ExpectedOutcome.NegativeRejected),
        new(
            "movie-ambiguous-remakes",
            "Dune.mkv",
            MediaKind.Movie,
            "Dune",
            null,
            ExpectedOutcome.AmbiguousManual),
        new(
            "episode-positive-exact-season",
            "The.Office.S02E03.mkv",
            MediaKind.Episode,
            "The Office",
            null,
            ExpectedOutcome.PositiveApplyReady,
            ProviderSeason: 2,
            ProviderEpisode: 3,
            ExpectedDestination: "The Office - S02E03 - Candidate.mkv"),
        new(
            "episode-negative-wrong-season",
            "The.Office.S01E03.mkv",
            MediaKind.Episode,
            "The Office",
            null,
            ExpectedOutcome.NegativeRejected,
            ProviderSeason: 2,
            ProviderEpisode: 3),
        new(
            "episode-negative-missing-season",
            "The.Office.mkv",
            MediaKind.Episode,
            "The Office",
            null,
            ExpectedOutcome.NegativeRejected,
            ProviderSeason: 2,
            ProviderEpisode: 3),
        new(
            "episode-negative-absent-episode",
            "The.Office.S02E99.mkv",
            MediaKind.Episode,
            "The Office",
            null,
            ExpectedOutcome.NegativeRejected,
            ProviderSeason: 2,
            ProviderEpisode: 3),
        new(
            "episode-negative-near-title",
            "Sherlock.S01E01.mkv",
            MediaKind.Episode,
            "Young Sherlock",
            null,
            ExpectedOutcome.NegativeRejected,
            ProviderSeason: 1,
            ProviderEpisode: 1)
    ];

    public static IEnumerable<object[]> Corpus =>
        Cases.Select(testCase => new object[] { testCase });

    public static IEnumerable<object[]> UnsafeCorpus =>
        Cases.Where(testCase => testCase.Expected != ExpectedOutcome.PositiveApplyReady)
            .Select(testCase => new object[] { testCase });

    [Theory]
    [MemberData(nameof(Corpus))]
    public async Task ProductionPipelineAndPreview_CorpusIdentityLabelsMatchObservedGate(
        NearMatchCase testCase)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_near_match_").FullName;
        try
        {
            var source = Path.Combine(root, testCase.FileName);
            await File.WriteAllTextAsync(source, testCase.Label);
            var movieProvider = CreateMovieProvider(testCase);
            var episodeProvider = CreateEpisodeProvider(testCase);
            var pipeline = new MatchingPipeline(
                [episodeProvider.Object],
                [movieProvider.Object]);

            var match = await pipeline.ProcessAsync(source);
            var preview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var renamePattern = testCase.MediaKind == MediaKind.Movie
                ? "{n} ({y})"
                : "{n} - {s00e00} - {t}";
            var plan = await preview.PreviewPlanAsync(
                [source],
                renamePattern,
                Path.Combine(root, "library"),
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            switch (testCase.Expected)
            {
                case ExpectedOutcome.PositiveApplyReady:
                    match.IsApplyReady.Should().BeTrue(testCase.Label);
                    plan.Items[0].Success.Should().BeTrue(testCase.Label);
                    var identity = plan.Items[0].Identity;
                    identity.Should().NotBeNull(testCase.Label);
                    identity!.Title.Should().Be(testCase.ProviderTitle);
                    identity.Year.Should().Be(testCase.ProviderYear);
                    identity.Season.Should().Be(testCase.ProviderSeason);
                    identity.EpisodeNumber.Should().Be(testCase.ProviderEpisode);
                    identity.EpisodeTitle.Should().Be(testCase.MediaKind == MediaKind.Episode ? "Candidate" : null);
                    identity.ProviderSource.Should().Be(testCase.MediaKind == MediaKind.Movie ? "TMDb" : "TVDb");
                    identity.ProviderId.Should().Be("42");
                    plan.Items[0].NewPath.Should().Be(
                        Path.Combine(root, "library", testCase.ExpectedDestination!));
                    break;
                case ExpectedOutcome.AmbiguousManual:
                    match.IsAmbiguous.Should().BeTrue(testCase.Label);
                    match.IsApplyReady.Should().BeFalse(testCase.Label);
                    plan.Items[0].Success.Should().BeFalse(testCase.Label);
                    plan.Items[0].Warnings.Should().Contain(
                        warning => warning.Contains("manual", StringComparison.OrdinalIgnoreCase));
                    break;
                case ExpectedOutcome.NegativeRejected:
                    match.IsApplyReady.Should().BeFalse(testCase.Label);
                    plan.Items[0].Success.Should().BeFalse(testCase.Label);
                    break;
                default:
                    throw new InvalidOperationException("Unknown corpus outcome.");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(UnsafeCorpus))]
    public async Task UnsafeAutomaticCorpusCases_PreviewAndApplyLeavePhysicalFileSystemUnchanged(
        NearMatchCase testCase)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_near_match_apply_").FullName;
        try
        {
            var source = Path.Combine(root, testCase.FileName);
            await File.WriteAllTextAsync(source, "disposable-original-payload");
            var pipeline = new MatchingPipeline(
                [CreateEpisodeProvider(testCase).Object],
                [CreateMovieProvider(testCase).Object]);
            var preview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var organization = new FileOrganizationService(
                preview,
                new PhysicalFileSystem());

            var renamePattern = testCase.MediaKind == MediaKind.Movie
                ? "{n} ({y})"
                : "{n} - {s00e00} - {t}";
            var plan = await preview.PreviewPlanAsync(
                [source],
                renamePattern,
                Path.Combine(root, "library"),
                RenameAction.Move);
            var results = await organization.ApplyAsync(plan);

            plan.Items.Should().ContainSingle().Which.Success.Should().BeFalse(testCase.Label);
            results.Should().ContainSingle().Which.Success.Should().BeFalse(testCase.Label);
            (await File.ReadAllTextAsync(source)).Should().Be("disposable-original-payload");
            Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Should().Equal(source);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AmbiguousDuneCorpus_CanBeExplicitlyDisambiguatedByUserSelection()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_manual_selection_").FullName;
        try
        {
            var source = Path.Combine(root, "Dune.mkv");
            await File.WriteAllTextAsync(source, "manual-selection-payload");
            var testCase = new NearMatchCase(
                "movie-ambiguous-remakes",
                "Dune.mkv",
                MediaKind.Movie,
                "Dune",
                null,
                ExpectedOutcome.AmbiguousManual);
            var provider = CreateMovieProvider(testCase);
            provider
                .Setup(candidate => candidate.GetMovieInfoAsync(
                    It.Is<Movie>(movie => movie.TmdbId == 438631),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MovieInfo(
                    "Dune", 2021, 438631, null, null, null, null, null, null, null,
                    [], [], []));
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var preview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());

            var automatic = await pipeline.ProcessAsync(source);
            var reviewed = await ((IMatchSelectionPreviewService)preview)
                .PreviewSelectedAsync(
                    source,
                    new MatchSelection(
                        "TMDb",
                        providerId: "438631",
                        title: "Dune",
                        year: 2021),
                    "{n} ({y})",
                    Path.Combine(root, "library"));

            automatic.IsAmbiguous.Should().BeTrue();
            automatic.IsApplyReady.Should().BeFalse();
            reviewed.Success.Should().BeTrue();
            reviewed.Identity.Should().NotBeNull();
            reviewed.Identity!.Title.Should().Be("Dune");
            reviewed.Identity.Year.Should().Be(2021);
            reviewed.Identity.ProviderSource.Should().Be("TMDb");
            reviewed.Identity.ProviderId.Should().Be("438631");
            reviewed.NewPath.Should().Be(Path.Combine(root, "library", "Dune (2021).mkv"));
            provider.Verify(candidate => candidate.SearchAsync(
                "Dune", null, It.IsAny<CancellationToken>()), Times.Once);
            (await File.ReadAllTextAsync(source)).Should().Be("manual-selection-payload");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static Mock<IMovieProvider> CreateMovieProvider(NearMatchCase testCase)
    {
        var provider = new Mock<IMovieProvider>();
        provider.Setup(candidate => candidate.Name).Returns("TMDb");
        provider.As<IMetadataProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns("tmdb");
        if (testCase.MediaKind != MediaKind.Movie)
        {
            provider
                .Setup(candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            return provider;
        }

        if (testCase.FileName == "Dune.mkv")
        {
            provider
                .Setup(candidate => candidate.SearchAsync(
                    "Dune",
                    null,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new Movie("Dune", 1984, TmdbId: 841),
                    new Movie("Dune", 2021, TmdbId: 438631)
                ]);
            provider
                .Setup(candidate => candidate.GetMovieInfoAsync(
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
            return provider;
        }

        provider
            .Setup(candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie(testCase.ProviderTitle, testCase.ProviderYear!.Value, TmdbId: 42)]);
        provider
            .Setup(candidate => candidate.GetMovieInfoAsync(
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
        return provider;
    }

    private static Mock<IEpisodeProvider> CreateEpisodeProvider(NearMatchCase testCase)
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(candidate => candidate.Name).Returns("TVDb");
        provider.As<IMetadataProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns("tvdb");
        if (testCase.MediaKind != MediaKind.Episode)
        {
            provider
                .Setup(candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            return provider;
        }

        provider
            .Setup(candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult(testCase.ProviderTitle, 42)]);
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Episode(
                    testCase.ProviderTitle,
                    testCase.ProviderSeason!.Value,
                    testCase.ProviderEpisode!.Value,
                    "Candidate",
                    SeriesId: "42")
            ]);
        provider
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                testCase.ProviderTitle,
                "42",
                null,
                null,
                null,
                null,
                null,
                []));
        return provider;
    }

    public enum MediaKind
    {
        Movie,
        Episode
    }

    public enum ExpectedOutcome
    {
        PositiveApplyReady,
        AmbiguousManual,
        NegativeRejected
    }

    public sealed record NearMatchCase(
        string Label,
        string FileName,
        MediaKind MediaKind,
        string ProviderTitle,
        int? ProviderYear,
        ExpectedOutcome Expected,
        int? ProviderSeason = null,
        int? ProviderEpisode = null,
        string? ExpectedDestination = null);
}
