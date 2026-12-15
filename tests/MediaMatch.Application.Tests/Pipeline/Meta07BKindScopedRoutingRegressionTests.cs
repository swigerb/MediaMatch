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
    [Fact]
    public async Task ProcessBatchAsync_TmdbTv_RoutesOnlyEpisodeItemsToTmdb()
    {
        var tmdbEpisode = CreateEpisodeProvider("tmdb", "TMDB");
        var tmdbMovie = CreateMovieProvider("tmdb", "TMDB");
        var omdbMovie = CreateMovieProvider("omdb", "OMDb");
        var registry = CreateRegistry(
            tmdbEpisode.Unified.Object,
            tmdbMovie.Unified.Object,
            omdbMovie.Unified.Object);
        var pipeline = new MatchingPipeline(
            [tmdbEpisode.Adapter.Object],
            [tmdbMovie.Adapter.Object, omdbMovie.Adapter.Object],
            providerRegistry: registry);

        await pipeline.ProcessBatchAsync(
            ["Breaking.Bad.S01E01.mkv", "Inception.2010.mkv"],
            "tmdb_tv");

        tmdbEpisode.Adapter.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        tmdbMovie.Adapter.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        omdbMovie.Adapter.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData("tmdb")]
    [InlineData("omdb")]
    public async Task ProcessBatchAsync_MovieDatasource_RoutesOnlyMovieItems(
        string datasource)
    {
        var tmdbEpisode = CreateEpisodeProvider("tmdb", "TMDB");
        var tmdbMovie = CreateMovieProvider("tmdb", "TMDB");
        var omdbMovie = CreateMovieProvider("omdb", "OMDb");
        var registry = CreateRegistry(
            tmdbEpisode.Unified.Object,
            tmdbMovie.Unified.Object,
            omdbMovie.Unified.Object);
        var pipeline = new MatchingPipeline(
            [tmdbEpisode.Adapter.Object],
            [tmdbMovie.Adapter.Object, omdbMovie.Adapter.Object],
            providerRegistry: registry);

        await pipeline.ProcessBatchAsync(
            ["Breaking.Bad.S01E01.mkv", "Inception.2010.mkv"],
            datasource);

        if (datasource == "tmdb")
        {
            tmdbMovie.Adapter.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            tmdbEpisode.Adapter.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            omdbMovie.Adapter.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        else
        {
            omdbMovie.Adapter.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
            tmdbEpisode.Adapter.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            tmdbMovie.Adapter.Verify(
                provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }

    [Fact]
    public async Task ProcessBatchAsync_OmdbTv_NeverQueriesMovieProvider()
    {
        var tmdbEpisode = CreateEpisodeProvider("tmdb", "TMDB");
        var tmdbMovie = CreateMovieProvider("tmdb", "TMDB");
        var omdbMovie = CreateMovieProvider("omdb", "OMDb");
        var registry = CreateRegistry(
            tmdbEpisode.Unified.Object,
            tmdbMovie.Unified.Object,
            omdbMovie.Unified.Object);
        var pipeline = new MatchingPipeline(
            [tmdbEpisode.Adapter.Object],
            [tmdbMovie.Adapter.Object, omdbMovie.Adapter.Object],
            providerRegistry: registry);

        var act = () => pipeline.ProcessBatchAsync(
            ["Breaking.Bad.S01E01.mkv", "Inception.2010.mkv"],
            "omdb_tv");

        await act.Should().ThrowAsync<NotSupportedException>();
        tmdbEpisode.Adapter.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        tmdbMovie.Adapter.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        omdbMovie.Adapter.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static MediaProviderRegistry CreateRegistry(
        params IMediaMetadataProvider[] providers) =>
        new(providers);

    private static EpisodeProviderPair CreateEpisodeProvider(
        string id,
        string displayName)
    {
        var unified = new Mock<IMediaMetadataProvider>();
        unified.SetupGet(provider => provider.Id).Returns(id);
        unified.SetupGet(provider => provider.DisplayName).Returns(displayName);
        unified.SetupGet(provider => provider.SupportedKinds)
            .Returns(id == "tmdb"
                ? MediaKinds.Movie | MediaKinds.TvEpisode
                : MediaKinds.TvEpisode);
        unified.SetupGet(provider => provider.AuthMode)
            .Returns(ProviderAuthMode.ApiKey);
        unified.SetupGet(provider => provider.IsConfigured).Returns(true);

        var adapter = new Mock<IEpisodeProvider>();
        adapter.SetupGet(provider => provider.Name).Returns(displayName);
        adapter.As<IProviderIdentity>()
            .SetupGet(provider => provider.ProviderId).Returns(id);
        adapter
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        adapter.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured).Returns(true);
        return new EpisodeProviderPair(unified, adapter);
    }

    private static MovieProviderPair CreateMovieProvider(
        string id,
        string displayName)
    {
        var unified = new Mock<IMediaMetadataProvider>();
        unified.SetupGet(provider => provider.Id).Returns(id);
        unified.SetupGet(provider => provider.DisplayName).Returns(displayName);
        unified.SetupGet(provider => provider.SupportedKinds)
            .Returns(id == "tmdb"
                ? MediaKinds.Movie | MediaKinds.TvEpisode
                : MediaKinds.Movie);
        unified.SetupGet(provider => provider.AuthMode)
            .Returns(ProviderAuthMode.ApiKey);
        unified.SetupGet(provider => provider.IsConfigured).Returns(true);

        var adapter = new Mock<IMovieProvider>();
        adapter.SetupGet(provider => provider.Name).Returns(displayName);
        adapter.As<IProviderIdentity>()
            .SetupGet(provider => provider.ProviderId).Returns(id);
        adapter
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        adapter.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured).Returns(true);
        return new MovieProviderPair(unified, adapter);
    }

    private sealed record EpisodeProviderPair(
        Mock<IMediaMetadataProvider> Unified,
        Mock<IEpisodeProvider> Adapter);

    private sealed record MovieProviderPair(
        Mock<IMediaMetadataProvider> Unified,
        Mock<IMovieProvider> Adapter);
}
