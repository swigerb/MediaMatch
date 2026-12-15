using FluentAssertions;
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

        VerifyAdapterCalls(fixture, providerId, rightKind);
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

        VerifyTieredCalls(fixture, providerId, rightKind);
        fixture.TmdbEpisode.Object.Should().NotBeNull();
        fixture.TmdbMovie.Object.Should().NotBeNull();
        fixture.OmdbEpisode.Object.Should().NotBeNull();
        fixture.OmdbMovie.Object.Should().NotBeNull();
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

    private static void VerifyAdapterCalls(
        ProviderFixture fixture,
        string providerId,
        MediaKinds rightKind)
    {
        if (rightKind == MediaKinds.TvEpisode)
        {
            var rightEpisode = providerId == "tmdb"
                ? fixture.TmdbEpisode
                : fixture.OmdbEpisode;
            var wrongEpisode = providerId == "tmdb"
                ? fixture.OmdbEpisode
                : fixture.TmdbEpisode;

            rightEpisode.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            wrongEpisode.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        else
        {
            var rightMovie = providerId == "tmdb"
                ? fixture.TmdbMovie
                : fixture.OmdbMovie;
            var wrongMovie = providerId == "tmdb"
                ? fixture.OmdbMovie
                : fixture.TmdbMovie;

            rightMovie.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            wrongMovie.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        if (rightKind == MediaKinds.TvEpisode)
        {
            fixture.TmdbMovie.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            fixture.OmdbMovie.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        else
        {
            fixture.TmdbEpisode.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            fixture.OmdbEpisode.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }

    private static void VerifyTieredCalls(
        ProviderFixture fixture,
        string providerId,
        MediaKinds rightKind)
    {
        var rightUnified = providerId == "tmdb"
            ? fixture.TmdbUnified
            : fixture.OmdbUnified;
        var wrongUnified = providerId == "tmdb"
            ? fixture.OmdbUnified
            : fixture.TmdbUnified;

        rightUnified.Verify(
            provider => provider.SearchAsync(
                It.Is<MediaSearchQuery>(query => query.Kind == rightKind),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        rightUnified.Verify(
            provider => provider.SearchAsync(
                It.Is<MediaSearchQuery>(query =>
                    rightKind == MediaKinds.TvEpisode
                        ? query.Kind == MediaKinds.Movie
                        : query.Kind == MediaKinds.TvEpisode),
                It.IsAny<CancellationToken>()),
            Times.Never);
        wrongUnified.Verify(
            provider => provider.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        fixture.TmdbEpisode.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        fixture.OmdbEpisode.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        fixture.TmdbMovie.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        fixture.OmdbMovie.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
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
