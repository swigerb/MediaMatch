using FluentAssertions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Metadata;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Pipeline;

public sealed class MatchingPipelineTests
{
    private readonly Mock<IEpisodeProvider> _episodeProvider = new();
    private readonly Mock<IMovieProvider> _movieProvider = new();

    private MatchingPipeline CreatePipeline() =>
        new([_episodeProvider.Object], [_movieProvider.Object]);

    private static void SetProviderId<T>(Mock<T> provider, string providerId)
        where T : class =>
        provider.As<IProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns(providerId);

    [Fact]
    public async Task SearchByTitleAsync_EpisodeQuery_PreservesFileIdentityAndEnrichesCandidate()
    {
        _episodeProvider.Setup(provider => provider.Name).Returns("TVmaze");
        SetProviderId(_episodeProvider, "tvmaze");
        _episodeProvider
            .Setup(provider => provider.SearchAsync(
                "office",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("The Office", 526)]);
        _episodeProvider
            .Setup(provider => provider.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new Episode("The Office", 1, 1, "Pilot", SeriesId: "526"),
                new Episode("The Office", 1, 2, "Diversity Day", SeriesId: "526")
            ]);
        _episodeProvider
            .Setup(provider => provider.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "The Office",
                "526",
                "A workplace comedy.",
                "NBC",
                "Ended",
                8.5,
                22,
                ["Comedy"],
                "https://example.test/office.jpg",
                StartDate: new SimpleDate(2005, 3, 24),
                Country: "US"));

        var candidates = await ((IManualMatchSearchPipeline)CreatePipeline())
            .SearchByTitleAsync(
                "The.Wrong.Title.S01E02.mkv",
                "office");

        var candidate = candidates.Should().ContainSingle().Which;
        candidate.Title.Should().Be("The Office");
        candidate.Season.Should().Be(1);
        candidate.EpisodeNumber.Should().Be(2);
        candidate.EpisodeTitle.Should().Be("Diversity Day");
        candidate.Network.Should().Be("NBC");
        candidate.Country.Should().Be("US");
        candidate.Status.Should().Be("Ended");
        candidate.PosterUrl.Should().Be("https://example.test/office.jpg");
        candidate.ProviderKey.Should().Be("tvmaze");
    }

    [Fact]
    public async Task SearchByTitleAsync_AllProvidersFail_ThrowsInsteadOfReportingNoMatches()
    {
        _movieProvider.SetupGet(provider => provider.Name).Returns("Broken");
        SetProviderId(_movieProvider, "broken");
        _movieProvider
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Provider unavailable"));

        var act = () => ((IManualMatchSearchPipeline)CreatePipeline())
            .SearchByTitleAsync("Movie.2020.mkv", "Movie");

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*providers*failed*");
    }

    [Fact]
    public async Task SearchByTitleAsync_SuccessfulProviderWithNoHits_ReturnsEmpty()
    {
        _movieProvider.SetupGet(provider => provider.Name).Returns("Empty");
        SetProviderId(_movieProvider, "empty");
        _movieProvider
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var candidates = await ((IManualMatchSearchPipeline)CreatePipeline())
            .SearchByTitleAsync("Movie.2020.mkv", "Movie");

        candidates.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchByTitleAsync_PartialProviderFailure_PreservesSuccessfulEmpty()
    {
        var failing = new Mock<IMovieProvider>();
        failing.SetupGet(provider => provider.Name).Returns("Broken");
        SetProviderId(failing, "broken");
        failing
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Provider unavailable"));
        _movieProvider.SetupGet(provider => provider.Name).Returns("Empty");
        SetProviderId(_movieProvider, "empty");
        _movieProvider
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var pipeline = new MatchingPipeline([], [failing.Object, _movieProvider.Object]);

        var candidates = await ((IManualMatchSearchPipeline)pipeline)
            .SearchByTitleAsync("Movie.2020.mkv", "Movie");

        candidates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchByTitleAsync_OfflineIndexWithRemoteOutage_NeverCountsLocalAnswerAsSuccess(
        bool localHit)
    {
        _movieProvider.SetupGet(provider => provider.Name).Returns("Broken");
        SetProviderId(_movieProvider, "broken");
        _movieProvider
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Provider unavailable"));
        var localIndex = new Mock<IMediaMetadataProvider>();
        localIndex.SetupGet(provider => provider.Id).Returns("imdb-local");
        localIndex.SetupGet(provider => provider.DisplayName).Returns("IMDb (offline)");
        localIndex.SetupGet(provider => provider.SupportedKinds).Returns(MediaKinds.Movie);
        localIndex.SetupGet(provider => provider.AuthMode).Returns(ProviderAuthMode.LocalIndex);
        localIndex.SetupGet(provider => provider.IsConfigured).Returns(true);
        localIndex
            .Setup(provider => provider.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(localHit
                ? [new MediaCandidate("tt0000001", "Movie", MediaKinds.Movie, PremiereYear: 2020)]
                : []);
        var pipeline = new MatchingPipeline(
            [],
            [_movieProvider.Object],
            providerRegistry: new MediaProviderRegistry([localIndex.Object]));

        var act = () => ((IManualMatchSearchPipeline)pipeline)
            .SearchByTitleAsync("Movie.2020.mkv", "Movie");

        if (localHit)
        {
            (await act()).Should().ContainSingle()
                .Which.ProviderId.Should().Be("tt0000001");
        }
        else
        {
            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*remote*providers*failed*");
        }
    }

    [Fact]
    public async Task ProcessAsync_TvEpisode_MatchesViaEpisodeProvider()
    {
        var searchResults = new List<SearchResult>
        {
            new("Breaking Bad", 1)
        };

        var episodes = new List<Episode>
        {
            new("Breaking Bad", 1, 2, "Cat's in the Bag...")
        };

        var seriesInfo = new SeriesInfo(
            "Breaking Bad", "1", "A chemistry teacher...", "AMC", "Ended",
            9.5, 47, ["Drama", "Thriller"]);

        _episodeProvider.Setup(p => p.Name).Returns("TestProvider");
        _episodeProvider
            .Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchResults);
        _episodeProvider
            .Setup(p => p.GetEpisodesAsync(It.IsAny<SearchResult>(), It.IsAny<SortOrder>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(episodes);
        _episodeProvider
            .Setup(p => p.GetSeriesInfoAsync(It.IsAny<SearchResult>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(seriesInfo);

        var pipeline = CreatePipeline();
        var result = await pipeline.ProcessAsync("Breaking.Bad.S01E02.720p.mkv");

        result.IsMatch.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.TvSeries);
        result.Episode.Should().NotBeNull();
        result.Episode!.SeriesName.Should().Be("Breaking Bad");
        result.ProviderSource.Should().Be("TestProvider");
    }

    [Fact]
    public async Task ProcessAsync_Movie_MatchesViaMovieProvider()
    {
        var movies = new List<Movie>
        {
            new("Inception", 2010, TmdbId: 27205)
        };

        var movieInfo = new MovieInfo(
            "Inception", 2010, 27205, "tt1375666",
            "A thief who steals...", "Your mind is the scene of the crime.",
            null, 8.8, 148, "PG-13",
            ["Action", "Sci-Fi"], [], []);

        _movieProvider.Setup(p => p.Name).Returns("TestMovieProvider");
        _movieProvider
            .Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(movies);
        _movieProvider
            .Setup(p => p.GetMovieInfoAsync(It.IsAny<Movie>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(movieInfo);

        var pipeline = CreatePipeline();
        var result = await pipeline.ProcessAsync("Inception.2010.1080p.BluRay.mkv");

        result.IsMatch.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.Movie);
        result.Movie.Should().NotBeNull();
        result.Movie!.Name.Should().Be("Inception");
        result.ProviderSource.Should().Be("TestMovieProvider");
    }

    [Fact]
    public async Task ProcessAsync_NoKeyedMovieResult_FallsBackToWikidata()
    {
        var tmdb = new Mock<IMovieProvider>();
        tmdb.SetupGet(provider => provider.Name).Returns("TMDb");
        tmdb.Setup(provider => provider.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var movie = new Movie(
            "The Matrix",
            1999,
            603,
            "tt0133093",
            ProviderId: "Q83495");
        var info = new MovieInfo(
            "The Matrix",
            1999,
            603,
            "tt0133093",
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            [],
            [],
            ProviderId: "Q83495");
        var wikidata = new Mock<IMovieProvider>();
        wikidata.SetupGet(provider => provider.Name).Returns("Wikidata");
        wikidata.Setup(provider => provider.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([movie]);
        wikidata.Setup(provider => provider.GetMovieInfoAsync(
                movie,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(info);
        var pipeline = new MatchingPipeline([], [tmdb.Object, wikidata.Object]);

        var result = await pipeline.ProcessAsync("The.Matrix.1999.mkv");

        result.IsApplyReady.Should().BeTrue();
        result.ProviderSource.Should().Be("Wikidata");
        result.Movie!.ProviderId.Should().Be("Q83495");
        result.Candidates.Should().ContainSingle()
            .Which.ProviderId.Should().Be("Q83495");
    }

    [Fact]
    public async Task ProcessAsync_MultipleYearlessWikidataMatches_RequiresReview()
    {
        var movies = new[]
        {
            new Movie("The Matrix", 1999, ProviderId: "Q83495"),
            new Movie("The Matrix", 2003, ProviderId: "Q10003")
        };
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("Wikidata");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Matrix",
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(movies);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie movie, CancellationToken _) =>
                new MovieInfo(
                    movie.Name,
                    movie.Year,
                    movie.TmdbId,
                    movie.ImdbId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    [],
                    [],
                    ProviderId: movie.ProviderId));
        var pipeline = new MatchingPipeline([], [provider.Object]);

        var result = await pipeline.ProcessAsync("The.Matrix.mkv");

        result.IsApplyReady.Should().BeFalse();
        result.IsAmbiguous.Should().BeTrue();
        result.Candidates.Should().HaveCount(2);
    }

    [Fact]
    public async Task ProcessAsync_ProviderOnly_RestrictsSearchAndPreservesAmbiguity()
    {
        var selected = new Mock<IMovieProvider>();
        selected.SetupGet(provider => provider.Name).Returns("Selected");
        SetProviderId(selected, "selected");
        selected.Setup(provider => provider.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new Movie("The Matrix", 1999, TmdbId: 603),
                new Movie("The Matrix", 1999, TmdbId: 604)
            ]);
        selected.Setup(provider => provider.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie movie, CancellationToken _) =>
                new MovieInfo(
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
        var excluded = new Mock<IMovieProvider>();
        excluded.SetupGet(provider => provider.Name).Returns("Excluded");
        SetProviderId(excluded, "excluded");
        var pipeline = new MatchingPipeline([], [selected.Object, excluded.Object]);

        var result = await pipeline.ProcessAsync(
            "The.Matrix.1999.mkv",
            MatchSelection.ForProvider("Selected"));

        result.IsAmbiguous.Should().BeTrue();
        result.IsApplyReady.Should().BeFalse();
        result.Candidates.Should().HaveCount(2);
        selected.VerifyAll();
        excluded.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_OrderedBeforeReplacements_QueryCanonicalProviderTitle()
    {
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.Is<Movie>(movie => movie.Name == "The Matrix" && movie.Year == 1999),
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
        var pipeline = new MatchingPipeline([], [provider.Object]);

        var root = Directory.CreateTempSubdirectory("mediamatch_ordered_transform_");
        var source = Path.Combine(root.FullName, "The.Matrixx.1999.mkv");
        await File.WriteAllTextAsync(source, "unchanged");
        var sourceBytes = await File.ReadAllBytesAsync(source);

        try
        {
            var result = await pipeline.ProcessAsync(
                source,
                new ParsedMetadataTransformOptions(
                    [
                        ReplacementRule.Parse("Matrixx=MATRIX"),
                        ReplacementRule.Parse("MATRIX=Matrix")
                    ]));

            result.IsApplyReady.Should().BeTrue();
            result.Movie.Should().NotBeNull();
            result.Movie!.Name.Should().Be("The Matrix");
            provider.Verify(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()),
                Times.Once);
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProcessAsync_ProviderOnlyWithBeforeReplacement_LimitsLookupAndUsesTransformedTitle()
    {
        var selected = new Mock<IMovieProvider>();
        selected.SetupGet(provider => provider.Name).Returns("Selected");
        SetProviderId(selected, "selected");
        selected.Setup(provider => provider.SearchAsync(
                "Dune",
                2021,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("Dune", 2021, TmdbId: 438631)]);
        selected.Setup(provider => provider.GetMovieInfoAsync(
                It.IsAny<Movie>(),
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
        var excluded = new Mock<IMovieProvider>();
        excluded.SetupGet(provider => provider.Name).Returns("Excluded");
        SetProviderId(excluded, "excluded");
        var pipeline = new MatchingPipeline([], [selected.Object, excluded.Object]);

        var result = await pipeline.ProcessAsync(
            "Dunee.2021.mkv",
            MatchSelection.ForProvider("Selected"),
            new ParsedMetadataTransformOptions([ReplacementRule.Parse("Dunee=Dune")]));

        result.IsApplyReady.Should().BeTrue();
        result.Movie!.Name.Should().Be("Dune");
        selected.Verify(candidate => candidate.SearchAsync(
            "Dune",
            2021,
            It.IsAny<CancellationToken>()),
            Times.Once);
        excluded.Verify(candidate => candidate.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<int?>(),
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_DetectedEpisodeWithTmdbId_UsesEpisodeProviderOnly()
    {
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(episodeProvider, "tmdb");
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
        var pipeline = new MatchingPipeline([episodeProvider.Object], [movieProvider.Object]);

        var result = await pipeline.ProcessAsync(
            "Breaking.Bad.S01E01.mkv",
            new MatchSelection("TMDb", "1399"));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.TvSeries);
        result.Episode!.SeriesName.Should().Be("Breaking Bad");
        episodeProvider.Verify(
            provider => provider.GetEpisodesAsync(
                It.Is<SearchResult>(series => series.Id == 1399),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        movieProvider.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_ParsedEpisodeWithTmdbId_UsesEpisodeProviderOnly()
    {
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(episodeProvider, "tmdb");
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
        var pipeline = new MatchingPipeline([episodeProvider.Object], [movieProvider.Object]);

        var result = await pipeline.ProcessAsync(
            "Breaking.Bad.S01E01.mkv",
            new MatchSelection("TMDb", "1399", mediaType: MediaType.TvSeries));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.TvSeries);
        result.Episode!.EpisodeNumber.Should().Be(1);
        movieProvider.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_ExplicitMovieWithTmdbId_UsesMovieProviderOnly()
    {
        var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        episodeProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(episodeProvider, "tmdb");
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(movieProvider, "tmdb");
        movieProvider.Setup(provider => provider.GetMovieInfoAsync(
                It.Is<Movie>(movie => movie.TmdbId == 438631),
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
        var pipeline = new MatchingPipeline([episodeProvider.Object], [movieProvider.Object]);

        var result = await pipeline.ProcessAsync(
            "Dune.2021.mkv",
            new MatchSelection("TMDb", "438631", mediaType: MediaType.Movie));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.Movie);
        result.Movie!.TmdbId.Should().Be(438631);
        episodeProvider.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_ExplicitCandidateWithBeforeReplacement_SearchesTransformedTitleAndSelectsCandidate()
    {
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        SetProviderId(provider, "tmdb");
        var first = new Movie("Dune", 2021, TmdbId: 1);
        var second = new Movie("Dune", 2021, TmdbId: 2);
        provider.Setup(candidate => candidate.SearchAsync(
                "Dune",
                2021,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([first, second]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                second,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "Dune",
                2021,
                2,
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

        var result = await pipeline.ProcessAsync(
            "Dunee.2021.mkv",
            new MatchSelection("TMDb", candidateIndex: 2),
            new ParsedMetadataTransformOptions([ReplacementRule.Parse("Dunee=Dune")]));

        result.IsApplyReady.Should().BeTrue();
        result.Movie!.TmdbId.Should().Be(2);
        provider.Verify(candidate => candidate.SearchAsync(
            "Dune",
            2021,
            It.IsAny<CancellationToken>()),
            Times.Once);
        provider.Verify(candidate => candidate.GetMovieInfoAsync(
            second,
            It.IsAny<CancellationToken>()),
            Times.Once);
        provider.Verify(candidate => candidate.GetMovieInfoAsync(
            first,
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_NoBeforeReplacement_SearchesUnchangedParsedTitle()
    {
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Matrixx",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.IsAny<Movie>(),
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
        var pipeline = new MatchingPipeline([], [provider.Object]);

        await pipeline.ProcessAsync(
            "The.Matrixx.1999.mkv",
            ParsedMetadataTransformOptions.None);

        provider.Verify(candidate => candidate.SearchAsync(
            "The Matrixx",
            1999,
            It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessAsync_BeforeReplacement_LocalProviderStillUsesRawFilePath()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_local_transform_");
        var source = Path.Combine(root.FullName, "The.Matrixx.1999.mkv");
        await File.WriteAllTextAsync(source, "synthetic");
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("NFO");
        var local = provider.As<ILocalMetadataProvider>();
        local.Setup(candidate => candidate.SearchByFileAsync(
                source,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        local.Setup(candidate => candidate.GetMovieInfoByFileAsync(
                source,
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
        var pipeline = new MatchingPipeline([], [provider.Object]);

        try
        {
            var result = await pipeline.ProcessAsync(
                source,
                new ParsedMetadataTransformOptions([ReplacementRule.Parse("Matrixx=Matrix")]));

            result.IsApplyReady.Should().BeTrue();
            result.Movie!.Name.Should().Be("The Matrix");
            local.Verify(candidate => candidate.SearchByFileAsync(
                source,
                It.IsAny<CancellationToken>()),
                Times.Once);
            provider.Verify(candidate => candidate.SearchAsync(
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
    public async Task ProcessAsync_UnknownType_ReturnsNoMatch()
    {
        var pipeline = CreatePipeline();
        var result = await pipeline.ProcessAsync("document.pdf");

        result.IsMatch.Should().BeFalse();
        result.MediaType.Should().Be(MediaType.Unknown);
    }

    [Fact]
    public async Task ProcessAsync_MusicFile_ReturnsNoMatch()
    {
        var pipeline = CreatePipeline();
        var result = await pipeline.ProcessAsync("song.mp3");

        result.IsMatch.Should().BeFalse();
        result.MediaType.Should().Be(MediaType.Music);
    }

    [Fact]
    public async Task ProcessAsync_NoProviderResults_ReturnsNoMatch()
    {
        _episodeProvider.Setup(p => p.Name).Returns("Empty");
        _episodeProvider
            .Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SearchResult>());

        var pipeline = CreatePipeline();
        var result = await pipeline.ProcessAsync("Show.S01E01.mkv");

        result.IsMatch.Should().BeFalse();
    }

    [Fact]
    public async Task ProcessAsync_ProviderThrows_ContinuesToNextProvider()
    {
        var failingProvider = new Mock<IEpisodeProvider>();
        failingProvider.Setup(p => p.Name).Returns("Failing");
        failingProvider
            .Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Network error"));

        var workingProvider = new Mock<IEpisodeProvider>();
        workingProvider.Setup(p => p.Name).Returns("Working");
        workingProvider
            .Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SearchResult> { new("Show", 1) });
        workingProvider
            .Setup(p => p.GetEpisodesAsync(It.IsAny<SearchResult>(), It.IsAny<SortOrder>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Episode> { new("Show", 1, 1, "Pilot") });
        workingProvider
            .Setup(p => p.GetSeriesInfoAsync(It.IsAny<SearchResult>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo("Show", "1", null, null, null, null, null, []));

        var pipeline = new MatchingPipeline(
            [failingProvider.Object, workingProvider.Object],
            [_movieProvider.Object]);

        var result = await pipeline.ProcessAsync("Show.S01E01.mkv");

        result.IsMatch.Should().BeTrue();
        result.ProviderSource.Should().Be("Working");
    }

    [Fact]
    public async Task ProcessBatchAsync_MultipleFiles_ReturnsResultsForAll()
    {
        _episodeProvider.Setup(p => p.Name).Returns("Test");
        _episodeProvider
            .Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SearchResult>());

        _movieProvider.Setup(p => p.Name).Returns("Test");
        _movieProvider
            .Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Movie>());

        var pipeline = CreatePipeline();
        var results = await pipeline.ProcessBatchAsync(["Show.S01E01.mkv", "Movie.2020.mkv"]);

        results.Should().HaveCount(2);
    }

    [Fact]
    public async Task ProcessAsync_EmptyPath_ThrowsArgumentException()
    {
        var pipeline = CreatePipeline();
        var act = () => pipeline.ProcessAsync("");
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ProcessBatchAsync_Cancellation_Throws()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();

        var pipeline = CreatePipeline();
        var act = () => pipeline.ProcessBatchAsync(["file.mkv"], cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ProcessBatchAsync_SelectedTmdbEpisodeProvider_DoesNotQueryAniDb()
    {
        var tmdb = new Mock<IEpisodeProvider>();
        tmdb.Setup(provider => provider.Name).Returns("TMDb");
        SetProviderId(tmdb, "tmdb");
        tmdb.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var anidb = new Mock<IEpisodeProvider>();
        anidb.Setup(provider => provider.Name).Returns("AniDB");
        SetProviderId(anidb, "anidb");
        var pipeline = new MatchingPipeline(
            [tmdb.Object, anidb.Object],
            [_movieProvider.Object]);

        await pipeline.ProcessBatchAsync(["Selected.Show.S01E01.mkv"], "tmdb_tv");

        tmdb.Verify(provider => provider.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        anidb.Verify(provider => provider.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessBatchAsync_SelectedWikidataProvider_DoesNotQueryTmdb()
    {
        var tmdb = new Mock<IMovieProvider>();
        tmdb.SetupGet(provider => provider.Name).Returns("TMDb");
        SetProviderId(tmdb, "tmdb");
        var wikidata = new Mock<IMovieProvider>();
        wikidata.SetupGet(provider => provider.Name).Returns("Wikidata");
        SetProviderId(wikidata, "wikidata");
        wikidata.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var pipeline = new MatchingPipeline(
            [],
            [tmdb.Object, wikidata.Object]);

        await pipeline.ProcessBatchAsync(
            ["The.Matrix.1999.mkv"],
            "wikidata");

        wikidata.Verify(provider => provider.SearchAsync(
            "The Matrix",
            1999,
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        tmdb.Verify(provider => provider.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<int?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_FilenameSeasonOutranksFolderRange()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(p => p.Name).Returns("TVDb");
        provider.Setup(p => p.SearchAsync("Show", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("Show", 1)]);
        provider.Setup(p => p.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Episode("Show", 2, 5, "Actual Episode", SeriesId: "1")
            ]);
        provider.Setup(p => p.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo("Show", "1", null, null, null, null, null, []));
        var pipeline = new MatchingPipeline([provider.Object], []);

        var result = await pipeline.ProcessAsync(
            @"C:\Show.S02E01-E10.COMPLETE\Show.S02E05.mkv");

        result.IsApplyReady.Should().BeTrue();
        result.Episode.Should().NotBeNull();
        result.Episode!.EpisodeNumber.Should().Be(5);
        result.EndEpisode.Should().BeNull();
    }

    [Theory]
    [InlineData("Show.S01E05.mkv", 2)]
    [InlineData("Show.mkv", 1)]
    public async Task ProcessAsync_MissingOrWrongSeason_ReturnsNoApplyReadyMatch(
        string fileName,
        int providerSeason)
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(p => p.Name).Returns("TVDb");
        provider.Setup(p => p.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("Show", 1)]);
        provider.Setup(p => p.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("Show", providerSeason, 5, "Episode")]);
        var pipeline = new MatchingPipeline([provider.Object], []);

        var result = await pipeline.ProcessAsync(fileName);

        result.IsApplyReady.Should().BeFalse();
        result.Episode.Should().BeNull();
    }

    [Theory]
    [InlineData("Home.Video.2005.mkv", "Home Video", 2019)]
    [InlineData("Real.Movie.2019.mkv", "Different Movie", 2019)]
    [InlineData("Real.Movie.2019.mkv", "Real Movie", 2020)]
    public async Task ProcessAsync_UnrelatedTitleOrYear_ReturnsNoMatch(
        string fileName,
        string providerTitle,
        int providerYear)
    {
        var provider = new Mock<IMovieProvider>();
        provider.Setup(p => p.Name).Returns("TMDb");
        provider.Setup(p => p.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie(providerTitle, providerYear)]);
        var pipeline = new MatchingPipeline([], [provider.Object]);

        var result = await pipeline.ProcessAsync(fileName);

        result.IsMatch.Should().BeFalse();
        provider.Verify(p => p.GetMovieInfoAsync(
            It.IsAny<Movie>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_MultiEpisode_CarriesRangeAndMergedTitles()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(p => p.Name).Returns("TVDb");
        provider.Setup(p => p.SearchAsync("Show", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("Show", 1)]);
        provider.Setup(p => p.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Episode("Show", 1, 1, "First"),
                new Episode("Show", 1, 2, "Second")
            ]);
        provider.Setup(p => p.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo("Show", "1", null, null, null, null, null, []));
        var pipeline = new MatchingPipeline([provider.Object], []);

        var result = await pipeline.ProcessAsync("Show.S01E01E02.mkv");

        result.IsApplyReady.Should().BeTrue();
        result.EndEpisode.Should().Be(2);
        result.Episode!.EndEpisode.Should().Be(2);
        result.Episode.Title.Should().Be("First & Second");
    }

    [Fact]
    public async Task ProcessAsync_AmbiguousMovie_PreservesCandidatesAsManualSuggestions()
    {
        _movieProvider.Setup(provider => provider.Name).Returns("TMDb");
        _movieProvider.Setup(provider => provider.SearchAsync(
                "Dune",
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Movie("Dune", 1984, TmdbId: 841),
                new Movie("Dune", 2021, TmdbId: 438631)
            ]);
        _movieProvider.Setup(provider => provider.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie movie, CancellationToken _) => new MovieInfo(
                movie.Name, movie.Year, movie.TmdbId, movie.ImdbId,
                null, null, null, null, null, null, [], [], []));
        var pipeline = CreatePipeline();

        var result = await pipeline.ProcessAsync("Dune.mkv");

        result.IsAmbiguous.Should().BeTrue();
        result.IsApplyReady.Should().BeFalse();
        result.Candidates.Should().HaveCount(2);
        pipeline.LastSuggestions.Select(suggestion => suggestion.Year)
            .Should().BeEquivalentTo([1984, 2021]);
    }

    [Fact]
    public async Task ProcessAsync_AmbiguousSeries_PreservesCandidatesAndBlocksApply()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(p => p.Name).Returns("TVDb");
        provider.Setup(p => p.SearchAsync("The Office", It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new SearchResult("The Office", 1001),
                new SearchResult("The Office", 2002)
            ]);
        provider.Setup(p => p.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("The Office", 1, 1, "Pilot")]);
        provider.Setup(p => p.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((SearchResult series, CancellationToken _) => new SeriesInfo(
                series.Name, series.Id.ToString(), null, null, null, null, null, [],
                StartDate: new SimpleDate(series.Id == 1001 ? 2001 : 2005, 1, 1)));
        var pipeline = new MatchingPipeline([provider.Object], []);

        var result = await pipeline.ProcessAsync("The.Office.S01E01.mkv");

        result.IsAmbiguous.Should().BeTrue();
        result.IsApplyReady.Should().BeFalse();
        result.Candidates.Should().HaveCount(2);
        pipeline.LastSuggestions.Select(suggestion => suggestion.ProviderId)
            .Should().BeEquivalentTo(["1001", "2002"]);
    }

    [Fact]
    public async Task ProcessAsync_LocalRangeWithoutSidecarRange_ReturnsNoMatch()
    {
        var local = new Mock<ILocalEpisodeProvider>();
        local.Setup(provider => provider.Name).Returns("NFO");
        local.Setup(provider => provider.SearchEpisodeByFileAsync(
                "Show.S01E01E02.mkv",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Episode("Show", 1, 1, "First"));
        var pipeline = new MatchingPipeline([local.Object], []);

        var result = await pipeline.ProcessAsync("Show.S01E01E02.mkv");

        result.IsMatch.Should().BeFalse();
    }

    [Fact]
    public async Task ProcessAsync_AutomaticMissingEpisodeIdentity_AllowsAnimeOpportunisticLookup()
    {
        const string seriesName = "Frieren";
        const string fileName = "[HorribleSubs] Frieren 1080p.mkv";
        var parser = new ReleaseInfoParser();
        var detector = new MediaDetector(parser);
        detector.DetectMediaType(fileName).Should().Be(MediaType.Anime);
        parser.ParseSeasonEpisode(fileName).Should().BeNull();
        parser.Parse(fileName).CleanTitle.Should().Be(seriesName);
        detector.Detect(fileName).Confidence.Should().BeGreaterThanOrEqualTo(0.60f);

        var provider = new Mock<IEpisodeProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("TVDb");
        var series = new SearchResult(seriesName, 1399);
        var episodeCandidate = new Episode(seriesName, 1, 1, "The Adventure");
        provider.Setup(candidate => candidate.SearchAsync(
                seriesName,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([series]);
        provider.Setup(candidate => candidate.GetEpisodesAsync(
                series,
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([episodeCandidate]);
        provider.Setup(candidate => candidate.GetSeriesInfoAsync(
                series,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                seriesName, "1399", null, null, null, null, null, []));
        var pipeline = new MatchingPipeline([provider.Object], []);

        var result = await pipeline.ProcessAsync(fileName);

        result.IsMatch.Should().BeFalse();
        result.MediaType.Should().Be(MediaType.Anime);
        result.IsApplyReady.Should().BeFalse();
        provider.Verify(candidate => candidate.SearchAsync(
            seriesName,
            It.IsAny<CancellationToken>()),
            Times.Once);
        provider.Verify(candidate => candidate.GetEpisodesAsync(
            series,
            It.IsAny<SortOrder>(),
            It.IsAny<CancellationToken>()),
            Times.Once);
        pipeline.LastSuggestions.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_ForcedEpisodeMissingIdentity_MakesNoRemoteQueries()
    {
        var provider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TVDb");
        var pipeline = new MatchingPipeline([provider.Object], []);

        var result = await pipeline.ProcessAsync(
            "Unknown.Series.1080p.mkv",
            new MatchingOptions(MediaType.TvSeries));

        result.IsMatch.Should().BeFalse();
        provider.Verify(candidate => candidate.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()),
            Times.Never);
        provider.Verify(candidate => candidate.GetEpisodesAsync(
            It.IsAny<SearchResult>(),
            It.IsAny<SortOrder>(),
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_PreloadedEpisodeSeries_UsesReviewedMetadataWithoutProviderLookup()
    {
        var provider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TVMaze");
        var series = new SearchResult("Severance", 101);
        IReadOnlyList<Episode> episodes =
        [
            new Episode(
                "Severance",
                1,
                1,
                "Good News About Hell")
        ];
        var info = new SeriesInfo(
            series.Name,
            "101",
            null,
            "Apple TV+",
            "Ended",
            null,
            null,
            []);
        var pipeline = new MatchingPipeline([provider.Object], []);
        var options = new MatchingOptions(
            mediaType: MediaType.TvSeries,
            selection: new MatchSelection(
                "TVMaze",
                "101",
                title: "Severance",
                mediaType: MediaType.TvSeries),
            episodeSeriesContext: new EpisodeSeriesContext(
                "TVMaze",
                series,
                info,
                episodes));

        var result = await pipeline.ProcessAsync(
            "Severance.S01E01.mkv",
            options);

        result.IsApplyReady.Should().BeTrue();
        result.ProviderSource.Should().Be("TVMaze");
        result.Episode.Should().BeEquivalentTo(
            episodes[0],
            options => options.Excluding(episode => episode.SeriesId));
        result.Episode!.SeriesId.Should().Be("101");
        result.SeriesInfo.Should().Be(info);
        provider.Verify(
            candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        provider.Verify(
            candidate => candidate.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        provider.Verify(
            candidate => candidate.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData("Severance.S01E01.mkv")]
    [InlineData("bonus.mkv")]
    public async Task ProcessAsync_AssignedEpisode_WinsOverTheFileName(string fileName)
    {
        var assigned = new Episode("Severance", 1, 2, "Half Loop & In Perpetuity", EndEpisode: 3);
        var options = new MatchingOptions(
            mediaType: MediaType.TvSeries,
            selection: new MatchSelection("TVMaze", "101", title: "Severance", mediaType: MediaType.TvSeries),
            episodeSeriesContext: new EpisodeSeriesContext(
                "TVMaze",
                new SearchResult("Severance", 101),
                new SeriesInfo("Severance", "101", null, null, null, null, null, []),
                [new Episode("Severance", 1, 1, "Good News About Hell"), assigned],
                assigned));

        var result = await new MatchingPipeline([], []).ProcessAsync(fileName, options);

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.Title.Should().Be(assigned.Title);
        result.Episode.EpisodeNumber.Should().Be(2);
        result.EndEpisode.Should().Be(3);
    }

    [Fact]
    public async Task ProcessAsync_LocalSeasonZeroAbsoluteAnimeIdentity_PreservesSpecialIdentityMatch()
    {
        var local = new Mock<ILocalEpisodeProvider>();
        local.SetupGet(provider => provider.Name).Returns("LocalEpisodeProvider");
        local.Setup(provider => provider.SearchEpisodeByFileAsync(
                "Naruto.Episode 42.mkv",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Episode(
                "Naruto",
                0,
                42,
                "Local Absolute Episode",
                AbsoluteNumber: 42,
                Special: 42));
        local.Setup(provider => provider.GetSeriesInfoByFileAsync(
                "Naruto.Episode 42.mkv",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Naruto", "1", null, null, null, null, null, []));
        var pipeline = new MatchingPipeline([local.Object], []);

        var result = await pipeline.ProcessAsync("Naruto.Episode 42.mkv");

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.Anime);
        result.Episode!.SeriesName.Should().Be("Naruto");
        result.Episode.Season.Should().Be(0);
        result.Episode.EpisodeNumber.Should().Be(42);
        result.Episode.AbsoluteNumber.Should().Be(42);
        result.Episode.Special.Should().Be(42);
        result.ProviderSource.Should().Be("LocalEpisodeProvider");
    }

    [Theory]
    // OMDb is a registered movie provider and is therefore a supported datasource.
    [InlineData("xattr")]
    public async Task ProcessBatchAsync_UnsupportedDatasource_ThrowsExplicitError(
        string datasource)
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(p => p.Name).Returns("TVDb");
        var pipeline = new MatchingPipeline([provider.Object], []);

        var act = () => pipeline.ProcessBatchAsync(
            ["Show.S01E01.mkv"],
            datasource);

        await act.Should().ThrowAsync<NotSupportedException>()
            .WithMessage($"*{datasource}*not supported*");
        provider.Verify(p => p.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessBatchAsync_UnconfiguredDatasource_ThrowsBeforeRequest()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(p => p.Name).Returns("TVDb");
        SetProviderId(provider, "tvdb");
        provider.As<IConfiguredMetadataProvider>()
            .SetupGet(candidate => candidate.IsConfigured)
            .Returns(false);
        var pipeline = new MatchingPipeline([provider.Object], []);

        var act = () => pipeline.ProcessBatchAsync(
            ["Show.S01E01.mkv"],
            "tvdb");

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*TVDb*not configured*");
        provider.Verify(p => p.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessAsync_UnconfiguredRegisteredDatasource_ReturnsTypedOutcomeWithoutRequest()
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(candidate => candidate.Id).Returns("tmdb");
        provider.SetupGet(candidate => candidate.DisplayName).Returns("TMDb");
        provider.SetupGet(candidate => candidate.SupportedKinds).Returns(MediaKinds.Movie);
        provider.SetupGet(candidate => candidate.AuthMode).Returns(ProviderAuthMode.ApiKey);
        provider.SetupGet(candidate => candidate.IsConfigured).Returns(false);
        var registry = new MediaProviderRegistry([provider.Object]);
        var resolver = new TieredMetadataResolver(
            registry,
            Mock.Of<IResolvedIdentityCache>(),
            []);
        var pipeline = new MatchingPipeline(
            [],
            [],
            providerRegistry: registry,
            tieredResolver: resolver);

        var result = await pipeline.ProcessAsync(
            "Synthetic.2026.mkv",
            new MatchingOptions(MediaType.Movie, datasource: "tmdb"));

        result.ResolutionStatus.Should().Be(MetadataResolutionStatus.NotConfigured);
        result.ResolutionProviderId.Should().Be("tmdb");
        provider.Verify(
            candidate => candidate.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessBatchAsync_AniDbFilenameDatasource_ExplainsTitleIndexLimitation()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.Setup(p => p.Name).Returns("AniDB");
        var pipeline = new MatchingPipeline([provider.Object], []);

        var act = () => pipeline.ProcessBatchAsync(
            ["Cowboy.Bebop.S01E01.mkv"],
            "anidb");

        await act.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*title matching is unavailable*");
        provider.Verify(p => p.SearchAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    public interface ILocalEpisodeProvider : IEpisodeProvider, ILocalMetadataProvider { }
}
