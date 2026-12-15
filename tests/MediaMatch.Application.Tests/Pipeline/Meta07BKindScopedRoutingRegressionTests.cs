using MediaMatch.Application.Metadata;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Pipeline;

public sealed class Meta07BKindScopedRoutingRegressionTests
{
    [Theory]
    [InlineData("tmdb_tv", "tmdb", MediaKinds.TvEpisode)]
    [InlineData("omdb_tv", "omdb", MediaKinds.TvEpisode)]
    [InlineData("tmdb", "tmdb", MediaKinds.Movie)]
    [InlineData("omdb", "omdb", MediaKinds.Movie)]
    public async Task ProcessBatchAsync_AdapterPath_RoutesOnlyRightKind(
        string datasource,
        string providerId,
        MediaKinds rightKind)
    {
        var fixture = CreateFixture();
        var pipeline = new MatchingPipeline(
            [fixture.TmdbEpisode.Object, fixture.OmdbEpisode.Object],
            [fixture.TmdbMovie.Object, fixture.OmdbMovie.Object],
            providerRegistry: fixture.Registry);

        await pipeline.ProcessBatchAsync(
            ["Breaking.Bad.S01E01.mkv", "Inception.2010.mkv"],
            datasource);

        VerifyAdapterSearches(fixture, providerId, rightKind);
    }

    [Theory]
    [InlineData("tmdb_tv", "tmdb", MediaKinds.TvEpisode)]
    [InlineData("omdb_tv", "omdb", MediaKinds.TvEpisode)]
    [InlineData("tmdb", "tmdb", MediaKinds.Movie)]
    [InlineData("omdb", "omdb", MediaKinds.Movie)]
    public async Task ProcessBatchAsync_PinnedTieredResolver_RoutesOnlyRightKind(
        string datasource,
        string providerId,
        MediaKinds rightKind)
    {
        var fixture = CreateFixture();
        var resolver = new TieredMetadataResolver(
            fixture.Registry,
            Mock.Of<IResolvedIdentityCache>(),
            []);
        var pipeline = new MatchingPipeline(
            [fixture.TmdbEpisode.Object, fixture.OmdbEpisode.Object],
            [fixture.TmdbMovie.Object, fixture.OmdbMovie.Object],
            providerRegistry: fixture.Registry,
            tieredResolver: resolver);

        await pipeline.ProcessBatchAsync(
            ["Breaking.Bad.S01E01.mkv", "Inception.2010.mkv"],
            datasource);

        foreach (var (id, unified) in new[] { ("tmdb", fixture.TmdbUnified), ("omdb", fixture.OmdbUnified) })
        {
            unified.Verify(p => p.SearchAsync(It.Is<MediaSearchQuery>(q => q.Kind == rightKind),
                It.IsAny<CancellationToken>()), id == providerId ? Times.AtLeastOnce() : Times.Never());
            unified.Verify(p => p.SearchAsync(It.Is<MediaSearchQuery>(q => q.Kind != rightKind),
                It.IsAny<CancellationToken>()), Times.Never);
        }
        VerifyAdapterSearches(fixture, providerId, MediaKinds.None);
    }

    private static ProviderFixture CreateFixture()
    {
        var tmdbUnified = CreateUnifiedProvider("tmdb", "TMDB");
        var omdbUnified = CreateUnifiedProvider("omdb", "OMDb");
        var tmdbEpisode = CreateEpisodeAdapter("tmdb", "TMDB");
        var omdbEpisode = CreateEpisodeAdapter("omdb", "OMDb");
        var tmdbMovie = CreateMovieAdapter("tmdb", "TMDB");
        var omdbMovie = CreateMovieAdapter("omdb", "OMDb");
        return new ProviderFixture(
            tmdbUnified,
            omdbUnified,
            tmdbEpisode,
            omdbEpisode,
            tmdbMovie,
            omdbMovie,
            new MediaProviderRegistry(
                [tmdbUnified.Object, omdbUnified.Object]));
    }

    private static Mock<IMediaMetadataProvider> CreateUnifiedProvider(
        string id,
        string displayName)
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(candidate => candidate.Id).Returns(id);
        provider.SetupGet(candidate => candidate.DisplayName).Returns(displayName);
        provider.SetupGet(candidate => candidate.SupportedKinds)
            .Returns(MediaKinds.Movie | MediaKinds.TvEpisode);
        provider.SetupGet(candidate => candidate.AuthMode)
            .Returns(ProviderAuthMode.ApiKey);
        provider.SetupGet(candidate => candidate.IsConfigured).Returns(true);
        provider
            .Setup(candidate => candidate.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((MediaSearchQuery query, CancellationToken _) =>
            [
                new MediaCandidate(
                    id,
                    query.Title,
                    query.Kind,
                    PremiereYear: query.Year,
                    ProviderSource: id)
            ]);
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.IsAny<MediaCandidate>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        return provider;
    }

    private static Mock<IEpisodeProvider> CreateEpisodeAdapter(
        string id,
        string displayName)
    {
        var adapter = new Mock<IEpisodeProvider>();
        adapter.SetupGet(provider => provider.Name).Returns(displayName);
        adapter.As<IProviderIdentity>()
            .SetupGet(provider => provider.ProviderId).Returns(id);
        adapter.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured).Returns(true);
        adapter
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        return adapter;
    }

    private static Mock<IMovieProvider> CreateMovieAdapter(
        string id,
        string displayName)
    {
        var adapter = new Mock<IMovieProvider>();
        adapter.SetupGet(provider => provider.Name).Returns(displayName);
        adapter.As<IProviderIdentity>()
            .SetupGet(provider => provider.ProviderId).Returns(id);
        adapter.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured).Returns(true);
        adapter
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        return adapter;
    }

    private static void VerifyAdapterSearches(
        ProviderFixture fixture,
        string providerId,
        MediaKinds rightKind)
    {
        foreach (var (id, episode, movie) in new[]
        {
            ("tmdb", fixture.TmdbEpisode, fixture.TmdbMovie),
            ("omdb", fixture.OmdbEpisode, fixture.OmdbMovie)
        })
        {
            episode.Verify(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                id == providerId && rightKind == MediaKinds.TvEpisode ? Times.AtLeastOnce() : Times.Never());
            movie.Verify(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
                id == providerId && rightKind == MediaKinds.Movie ? Times.AtLeastOnce() : Times.Never());
        }
    }

    private sealed record ProviderFixture(
        Mock<IMediaMetadataProvider> TmdbUnified,
        Mock<IMediaMetadataProvider> OmdbUnified,
        Mock<IEpisodeProvider> TmdbEpisode,
        Mock<IEpisodeProvider> OmdbEpisode,
        Mock<IMovieProvider> TmdbMovie,
        Mock<IMovieProvider> OmdbMovie,
        MediaProviderRegistry Registry);
}
