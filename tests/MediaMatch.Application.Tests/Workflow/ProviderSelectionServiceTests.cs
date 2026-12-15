using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Enums;
using Moq;

namespace MediaMatch.Application.Tests.Workflow;

public sealed class ProviderSelectionServiceTests
{
    private static void SetProviderId<T>(Mock<T> provider, string providerId)
        where T : class =>
        provider.As<IProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns(providerId);

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void AmbiguityPolicy_UnattendedCandidateCount_IsApplySafeOnlyWhenUnique(
        int candidateCount,
        bool expected)
    {
        MatchAmbiguityPolicy.IsUnattendedSafe(candidateCount, selection: null)
            .Should().Be(expected);
    }

    [Fact]
    public void AmbiguityPolicy_ExplicitCandidateTwo_ResolvesExactIndex()
    {
        var selection = new MatchSelection("TMDb", candidateIndex: 2);

        MatchAmbiguityPolicy.ResolveIndex(3, selection).Should().Be(1);
    }

    [Fact]
    public void AmbiguityPolicy_OutOfRangeSelection_ReturnsNoCandidate()
    {
        var selection = new MatchSelection("TMDb", candidateIndex: 4);

        MatchAmbiguityPolicy.ResolveIndex(3, selection).Should().BeNull();
    }

    [Fact]
    public async Task SelectMovieAsync_CandidateTwo_AppliesExactlyCandidateTwo()
    {
        var first = new Movie("First", 2000, 1);
        var second = new Movie("Second", 2001, 2);
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        SetProviderId(provider, "tmdb");
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Query",
                2001,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([first, second]);
        provider
            .Setup(candidate => candidate.GetMovieInfoAsync(
                second,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(MovieInfo(second));
        var service = new ProviderSelectionService([provider.Object], []);

        var selected = await service.SelectMovieAsync(
            "Query",
            2001,
            new MatchSelection("TMDb", candidateIndex: 2));

        selected!.Movie.Should().Be(second);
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

    [Fact]
    public async Task SelectMovieAsync_ProviderId_BypassesSearch()
    {
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        SetProviderId(provider, "tmdb");
        provider
            .Setup(candidate => candidate.GetMovieInfoAsync(
                It.Is<Movie>(movie => movie.TmdbId == 42 && movie.Name == "Direct"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(MovieInfo(new Movie("Resolved", 2026, 42)));
        var service = new ProviderSelectionService([provider.Object], []);

        var selected = await service.SelectMovieAsync(
            "ignored query",
            null,
            new MatchSelection("themoviedb", providerId: "42", title: "Direct"));

        selected!.Movie.Name.Should().Be("Resolved");
        provider.Verify(
            candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SelectMovieAsync_WikidataProviderId_PreservesQidWithoutNumericConversion()
    {
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        var movieFromId = new Movie("Direct", 0, ProviderId: "Q83495");
        provider.As<IProviderStringIdMovieProvider>()
            .Setup(resolver => resolver.TryCreateMovieFromId(
                "Direct", null, "Q83495", out movieFromId))
            .Returns(true);
        provider.SetupGet(candidate => candidate.Name).Returns("Wikidata");
        SetProviderId(provider, "wikidata");
        provider
            .Setup(candidate => candidate.GetMovieInfoAsync(
                It.Is<Movie>(movie =>
                    movie.ProviderId == "Q83495" &&
                    movie.TmdbId == null &&
                    movie.Name == "Direct"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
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
                ProviderId: null));
        var service = new ProviderSelectionService([provider.Object], []);

        var selected = await service.SelectMovieAsync(
            "ignored query",
            null,
            new MatchSelection(
                "Wikidata",
                providerId: "Q83495",
                title: "Direct"));

        selected!.Movie.ProviderId.Should().Be("Q83495");
        selected.Movie.TmdbId.Should().Be(603);
        selected.Movie.ImdbId.Should().Be("tt0133093");
        provider.Verify(
            candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SelectMovieAsync_SelectedProviderRejectsQid_DoesNotFallbackToAnotherProvider()
    {
        var wikidata = new Mock<IMovieProvider>(MockBehavior.Strict);
        wikidata.SetupGet(candidate => candidate.Name).Returns("Wikidata");
        SetProviderId(wikidata, "wikidata");
        var rejectedMovie = new Movie("Rejected", 0);
        wikidata.As<IProviderStringIdMovieProvider>()
            .Setup(resolver => resolver.TryCreateMovieFromId(
                "The Matrix",
                1999,
                "Q0",
                out rejectedMovie))
            .Returns(false);

        var tmdb = new Mock<IMovieProvider>(MockBehavior.Strict);
        tmdb.SetupGet(candidate => candidate.Name).Returns("TMDb");
        SetProviderId(tmdb, "tmdb");
        var service = new ProviderSelectionService(
            [wikidata.Object, tmdb.Object],
            []);

        var act = () => service.SelectMovieAsync(
            "The Matrix",
            1999,
            new MatchSelection(
                "Wikidata",
                providerId: "Q0",
                title: "The Matrix",
                year: 1999,
                mediaType: MediaType.Movie));

        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*does not accept ID*");
        tmdb.Verify(
            candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        tmdb.Verify(
            candidate => candidate.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SelectSeriesAsync_ProviderId_BypassesSearch()
    {
        var provider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TVDb");
        SetProviderId(provider, "tvdb");
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.Is<SearchResult>(series => series.Id == 7),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Episode>());
        provider
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                It.Is<SearchResult>(series => series.Id == 7),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(SeriesInfo("Direct", "7"));
        var service = new ProviderSelectionService([], [provider.Object]);

        var selected = await service.SelectSeriesAsync(
            "ignored query",
            new MatchSelection("TVDb", providerId: "7", title: "Direct"));

        selected!.Series.Id.Should().Be(7);
        provider.Verify(
            candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SelectSeriesAsync_StringProviderId_PreservesExactIdentityWithoutSearchOrFallback()
    {
        var expected = new SearchResult(
            "Breaking Bad",
            0,
            ExternalIds: ExternalIds.Create(
                ExternalIdType.Imdb,
                "tt0903747"),
            ProviderId: "tt0903747");
        var omdb = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        omdb.SetupGet(candidate => candidate.Name).Returns("OMDb");
        SetProviderId(omdb, "omdb");
        omdb.As<IProviderStringIdEpisodeProvider>()
            .Setup(resolver => resolver.TryCreateSeriesFromId(
                "Breaking Bad",
                "tt0903747",
                out expected))
            .Returns(true);
        omdb
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.Is<SearchResult>(series => series.ProviderId == "tt0903747"),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new Episode(
                    "Breaking Bad",
                    1,
                    1,
                    "Pilot",
                    SeriesId: "tt0903747")
            ]);
        omdb
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                It.Is<SearchResult>(series => series.ProviderId == "tt0903747"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(SeriesInfo("Breaking Bad", "tt0903747"));
        var fallback = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        fallback.SetupGet(candidate => candidate.Name).Returns("TMDb");
        SetProviderId(fallback, "tmdb");
        var service = new ProviderSelectionService([], [omdb.Object, fallback.Object]);

        var selected = await service.SelectSeriesAsync(
            "Breaking Bad",
            new MatchSelection(
                "omdb",
                "tt0903747",
                title: "Breaking Bad",
                mediaType: MediaType.TvSeries));

        selected!.ProviderName.Should().Be("OMDb");
        selected.ProviderKey.Should().Be("omdb");
        selected.Series.StableId.Should().Be("tt0903747");
        selected.Series.ExternalIds!.ImdbId.Should().Be("tt0903747");
        selected.Episodes.Should().ContainSingle()
            .Which.SeriesId.Should().Be("tt0903747");
        omdb.Verify(
            candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        fallback.Verify(
            candidate => candidate.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SelectMovieAsync_CandidateIndexOutOfRange_ReturnsNoSelection()
    {
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        SetProviderId(provider, "tmdb");
        provider
            .Setup(candidate => candidate.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("Only", 2026)]);
        var service = new ProviderSelectionService([provider.Object], []);

        var selected = await service.SelectMovieAsync(
            "Query",
            null,
            new MatchSelection("TMDb", candidateIndex: 2));

        selected.Should().BeNull();
    }

    private static MovieInfo MovieInfo(Movie movie) =>
        new(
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
            []);

    private static SeriesInfo SeriesInfo(string name, string id) =>
        new(
            name,
            id,
            null,
            null,
            null,
            null,
            null,
            []);
}
