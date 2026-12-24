using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class MetadataProviderChainTests
{
    private static Mock<IMovieProvider> CreateMovieProvider(
        string name, IReadOnlyList<Movie>? movies = null, MovieInfo? movieInfo = null)
    {
        var mock = new Mock<IMovieProvider>();
        mock.Setup(p => p.Name).Returns(name);
        mock.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId)
            .Returns(name.ToLowerInvariant());
        mock.Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(movies ?? new List<Movie> { new("Movie", 2024) });
        mock.Setup(p => p.GetMovieInfoAsync(It.IsAny<Movie>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(movieInfo ?? new MovieInfo("Movie", 2024, null, null, null, null, null, null, null, null, [], [], []));
        return mock;
    }

    private static Mock<T> CreateLocalMovieProvider<T>(string name)
        where T : class, IMovieProvider, ILocalMetadataProvider
    {
        var mock = new Mock<T>();
        mock.Setup(p => p.Name).Returns(name);
        mock.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId)
            .Returns(name.ToLowerInvariant());
        mock.Setup(p => p.SearchByFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Movie> { new("Local Movie", 2024) });
        mock.Setup(p => p.GetMovieInfoByFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo("Local Movie", 2024, null, null, "Overview", null, null, null, null, null, [], [], []));
        mock.Setup(p => p.GetMovieInfoAsync(It.IsAny<Movie>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo("Local Movie", 2024, null, null, null, null, null, null, null, null, [], [], []));
        mock.Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Movie>());
        return mock;
    }

    public interface INfoMovieProvider : IMovieProvider, ILocalMetadataProvider { }
    public interface IXmlMovieProvider : IMovieProvider, ILocalMetadataProvider { }

    [Fact]
    public void MovieProviders_WithPreferLocal_LocalProvidersFirst()
    {
        var online = CreateMovieProvider("TMDb");
        var local = CreateLocalMovieProvider<INfoMovieProvider>("NFO");

        var chain = new MetadataProviderChain(
            new IMovieProvider[] { online.Object, local.Object },
            Array.Empty<IEpisodeProvider>(),
            new AppSettings { PreferLocalMetadata = true });

        chain.MovieProviders[0].Name.Should().Be("NFO");
        chain.MovieProviders[1].Name.Should().Be("TMDb");
    }

    [Fact]
    public void MovieProviders_WithoutPreferLocal_OriginalOrder()
    {
        var tmdb = CreateMovieProvider("TMDb");
        var local = CreateLocalMovieProvider<INfoMovieProvider>("NFO");

        var chain = new MetadataProviderChain(
            new IMovieProvider[] { tmdb.Object, local.Object },
            Array.Empty<IEpisodeProvider>(),
            new AppSettings { PreferLocalMetadata = false });

        chain.MovieProviders[0].Name.Should().Be("TMDb");
        chain.MovieProviders[1].Name.Should().Be("NFO");
    }

    [Fact]
    public async Task MatchMovieAsync_LocalProvider_BoostsConfidence()
    {
        var local = CreateLocalMovieProvider<INfoMovieProvider>("NFO");
        var chain = new MetadataProviderChain(
            new IMovieProvider[] { local.Object },
            Array.Empty<IEpisodeProvider>(),
            new AppSettings { PreferLocalMetadata = true });

        var result = await chain.MatchMovieAsync(@"C:\movie.mkv", 0.50f);

        result.IsMatch.Should().BeTrue();
        result.Confidence.Should().BeGreaterThan(0.50f); // NFO gets +0.30 boost
        result.ProviderSource.Should().Be("NFO");
    }

    [Fact]
    public async Task MatchMovieAsync_NoProviderFindsMovie_ReturnsNoMatch()
    {
        var empty = new Mock<IMovieProvider>();
        empty.Setup(p => p.Name).Returns("Empty");
        empty.Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Movie>());

        var chain = new MetadataProviderChain(
            new[] { empty.Object },
            Array.Empty<IEpisodeProvider>());

        var result = await chain.MatchMovieAsync(@"C:\movie.mkv", 0.70f);
        result.IsMatch.Should().BeFalse();
    }

    [Fact]
    public async Task MatchMovieAsync_ShortCircuitsOnHighConfidence()
    {
        var local = CreateLocalMovieProvider<INfoMovieProvider>("NFO");
        var online = CreateMovieProvider("TMDb");

        var chain = new MetadataProviderChain(
            new IMovieProvider[] { local.Object, online.Object },
            Array.Empty<IEpisodeProvider>(),
            new AppSettings { PreferLocalMetadata = true });

        var result = await chain.MatchMovieAsync(@"C:\movie.mkv", 0.70f);

        // NFO: 0.70 + 0.30 = 0.95 >= 0.90 threshold → short-circuit
        result.ProviderSource.Should().Be("NFO");
        online.Verify(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MatchMovieAsync_MultipleTopExactResults_PreservesAmbiguity()
    {
        var movies = new List<Movie>
        {
            new("Dune", 1984, TmdbId: 841),
            new("Dune", 2021, TmdbId: 438631)
        };
        var provider = CreateMovieProvider("TMDb", movies);
        var chain = new MetadataProviderChain(
            [provider.Object],
            Array.Empty<IEpisodeProvider>());

        var result = await chain.MatchMovieAsync("Dune.mkv", 0.90f);

        result.IsMatch.Should().BeTrue();
        result.IsAmbiguous.Should().BeTrue();
        result.IsApplyReady.Should().BeFalse();
        result.Movie.Should().BeNull();
        result.Candidates.Should().NotBeNull();
        result.Candidates!.Select(candidate => candidate.Year)
            .Should().BeEquivalentTo([1984, 2021]);
    }

    [Fact]
    public async Task MatchMovieAsync_YearDisambiguatesExactResults_ReturnsApplyReadyMatch()
    {
        var movies = new List<Movie>
        {
            new("Dune", 1984, TmdbId: 841),
            new("Dune", 2021, TmdbId: 438631)
        };
        var provider = CreateMovieProvider("TMDb", movies);
        var chain = new MetadataProviderChain(
            [provider.Object],
            Array.Empty<IEpisodeProvider>());

        var result = await chain.MatchMovieAsync("Dune.2021.mkv", 0.90f);

        result.IsAmbiguous.Should().BeFalse();
        result.IsApplyReady.Should().BeTrue();
        result.Movie!.Year.Should().Be(2021);
        result.Candidates.Should().ContainSingle();
    }

    [Fact]
    public async Task MatchMovieAsync_ProviderThrows_ContinuesToNext()
    {
        var failing = new Mock<IMovieProvider>();
        failing.Setup(p => p.Name).Returns("Failing");
        failing.Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("timeout"));

        var working = CreateMovieProvider("Working");
        var chain = new MetadataProviderChain(
            new[] { failing.Object, working.Object },
            Array.Empty<IEpisodeProvider>());

        var result = await chain.MatchMovieAsync(@"C:\movie.mkv", 0.90f);
        result.IsMatch.Should().BeTrue();
        result.ProviderSource.Should().Be("Working");
    }

    [Fact]
    public async Task MatchEpisodeAsync_RegistryProviderMissingLegacy_LogsOneWarning()
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(item => item.Id).Returns("fixture");
        provider.SetupGet(item => item.DisplayName).Returns("Fixture");
        provider.SetupGet(item => item.SupportedKinds).Returns(MediaKinds.TvEpisode);
        provider.SetupGet(item => item.AuthMode).Returns(ProviderAuthMode.Keyless);
        provider.SetupGet(item => item.IsConfigured).Returns(true);
        provider.Setup(item => item.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new MediaCandidate(
                    "1",
                    "Example",
                    MediaKinds.TvEpisode,
                    ProviderSeriesId: "1",
                    ProviderSource: "fixture"),
                new MediaCandidate(
                    "2",
                    "Example",
                    MediaKinds.TvEpisode,
                    ProviderSeriesId: "2",
                    ProviderSource: "fixture")
            ]);
        provider.Setup(item => item.GetEpisodesAsync(
                It.IsAny<MediaCandidate>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((MediaCandidate candidate, SortOrder _, CancellationToken _) =>
            [
                new Episode(
                    "Example",
                    1,
                    1,
                    "Pilot",
                    SeriesId: candidate.ProviderSeriesId ?? candidate.ProviderId)
            ]);
        var identityCache = new Mock<IResolvedIdentityCache>();
        identityCache
            .Setup(item => item.GetAsync(
                It.IsAny<ResolvedIdentityCacheKey>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<MediaCandidate>?)null);
        identityCache
            .Setup(item => item.SetAsync(
                It.IsAny<ResolvedIdentityCacheKey>(),
                It.IsAny<IReadOnlyList<MediaCandidate>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var registry = new MediaProviderRegistry([provider.Object]);
        var resolver = new TieredMetadataResolver(
            registry,
            identityCache.Object,
            []);
        var logger = new RecordingLogger<MetadataProviderChain>();
        var chain = new MetadataProviderChain(
            [],
            [],
            logger: logger,
            tieredResolver: resolver,
            pinnedProviderId: "fixture");

        var result = await chain.MatchEpisodeAsync(
            @"C:\media\Example.S01E01.mkv",
            0.7f,
            MediaType.TvSeries);

        result.IsApplyReady.Should().BeFalse();
        logger.Entries.Should()
            .ContainSingle(entry =>
                entry.Level == LogLevel.Warning &&
                entry.Message.Contains("fixture", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MatchEpisodeAsync_TieredCandidate_PassesStatusToLegacyProvider()
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(item => item.Id).Returns("fixture");
        provider.SetupGet(item => item.DisplayName).Returns("Fixture");
        provider.SetupGet(item => item.SupportedKinds).Returns(MediaKinds.TvEpisode);
        provider.SetupGet(item => item.AuthMode).Returns(ProviderAuthMode.ApiKey);
        provider.SetupGet(item => item.IsConfigured).Returns(true);
        provider.Setup(item => item.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new MediaCandidate(
                    "42",
                    "Example",
                    MediaKinds.TvEpisode,
                    ProviderSeriesId: "42",
                    Status: "Ended",
                    Season: 1,
                    EpisodeNumber: 1,
                    EpisodeTitle: "Pilot",
                    ProviderSource: "fixture")
            ]);
        var identityCache = new Mock<IResolvedIdentityCache>();
        identityCache
            .Setup(item => item.GetAsync(
                It.IsAny<ResolvedIdentityCacheKey>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<MediaCandidate>?)null);
        identityCache
            .Setup(item => item.SetAsync(
                It.IsAny<ResolvedIdentityCacheKey>(),
                It.IsAny<IReadOnlyList<MediaCandidate>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var legacy = new Mock<IEpisodeProvider>();
        legacy.SetupGet(item => item.Name).Returns("Fixture");
        legacy.As<IProviderIdentity>().SetupGet(item => item.ProviderId).Returns("fixture");
        legacy.Setup(item => item.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Example",
                "42",
                null,
                null,
                "Ended",
                null,
                null,
                []));
        var resolver = new TieredMetadataResolver(
            new MediaProviderRegistry([provider.Object]),
            identityCache.Object,
            []);
        var chain = new MetadataProviderChain(
            [],
            [legacy.Object],
            tieredResolver: resolver,
            pinnedProviderId: "fixture");

        var result = await chain.MatchEpisodeAsync(
            @"C:\media\Example.S01E01.mkv",
            0.7f,
            MediaType.TvSeries);

        result.IsApplyReady.Should().BeTrue();
        legacy.Verify(item => item.GetSeriesInfoAsync(
            It.Is<SearchResult>(series =>
                series.Id == 42 &&
                series.Status == "Ended"),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task MatchEpisodeAsync_AmbiguousTieredCandidates_CarryEnrichedReviewDetails()
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(item => item.Id).Returns("fixture");
        provider.SetupGet(item => item.DisplayName).Returns("Fixture");
        provider.SetupGet(item => item.SupportedKinds).Returns(MediaKinds.TvEpisode);
        provider.SetupGet(item => item.AuthMode).Returns(ProviderAuthMode.Keyless);
        provider.SetupGet(item => item.IsConfigured).Returns(true);
        provider.Setup(item => item.SearchAsync(
                It.IsAny<MediaSearchQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new MediaCandidate(
                    "526",
                    "The Office",
                    MediaKinds.TvEpisode,
                    ProviderSeriesId: "526",
                    Status: "Ended",
                    Season: 1,
                    EpisodeNumber: 1,
                    EpisodeTitle: "Pilot",
                    ProviderSource: "fixture"),
                new MediaCandidate(
                    "57168",
                    "The Office",
                    MediaKinds.TvEpisode,
                    ProviderSeriesId: "57168",
                    Season: 1,
                    EpisodeNumber: 1,
                    EpisodeTitle: "Pilot",
                    ProviderSource: "fixture")
            ]);
        var identityCache = new Mock<IResolvedIdentityCache>();
        identityCache
            .Setup(item => item.GetAsync(
                It.IsAny<ResolvedIdentityCacheKey>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<MediaCandidate>?)null);
        identityCache
            .Setup(item => item.SetAsync(
                It.IsAny<ResolvedIdentityCacheKey>(),
                It.IsAny<IReadOnlyList<MediaCandidate>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var legacy = new Mock<IEpisodeProvider>();
        legacy.SetupGet(item => item.Name).Returns("Fixture");
        legacy.As<IProviderIdentity>().SetupGet(item => item.ProviderId).Returns("fixture");
        legacy.Setup(item => item.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((SearchResult series, CancellationToken _) => series.Id == 526
                ? new SeriesInfo(
                    "The Office", "526", "Scranton paper company.", "NBC", "Ended",
                    null, null, [], PosterUrl: "https://example.test/526.jpg",
                    StartDate: new SimpleDate(2005, 3, 24), Country: "US")
                : new SeriesInfo(
                    "The Office", "57168", null, null, "Running",
                    null, null, [], StartDate: new SimpleDate(2024, 1, 1)));
        var resolver = new TieredMetadataResolver(
            new MediaProviderRegistry([provider.Object]),
            identityCache.Object,
            []);
        var chain = new MetadataProviderChain(
            [],
            [legacy.Object],
            tieredResolver: resolver,
            pinnedProviderId: "fixture");

        var result = await chain.MatchEpisodeAsync(
            @"C:\media\The.Office.S01E01.mkv",
            0.7f,
            MediaType.TvSeries);

        result.Candidates.Should().HaveCount(2);
        var original = result.Candidates!.Single(candidate => candidate.ProviderId == "526");
        original.Network.Should().Be("NBC");
        original.Country.Should().Be("US");
        original.PremiereYear.Should().Be(2005);
        original.PosterUrl.Should().Be("https://example.test/526.jpg");
        original.Synopsis.Should().Be("Scranton paper company.");
        original.Status.Should().Be("Ended");
        original.Year.Should().BeNull("only display-only review fields are enriched");
        var reboot = result.Candidates!.Single(candidate => candidate.ProviderId == "57168");
        reboot.PremiereYear.Should().Be(2024);
        reboot.Status.Should().Be("Running");
        reboot.Network.Should().BeNull("absent details are never invented");
        reboot.Country.Should().BeNull();
        reboot.PosterUrl.Should().BeNull();
    }

    [Fact]
    public async Task MatchEpisodeAsync_NoMatch_ReturnsNoMatch()
    {
        var empty = new Mock<IEpisodeProvider>();
        empty.Setup(p => p.Name).Returns("Empty");
        empty.Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<SearchResult>());

        var chain = new MetadataProviderChain(
            Array.Empty<IMovieProvider>(),
            new[] { empty.Object });

        var result = await chain.MatchEpisodeAsync(@"C:\show.mkv", 0.70f, MediaType.TvSeries);
        result.IsMatch.Should().BeFalse();
    }

    [Fact]
    public async Task MatchEpisodeAsync_OnlineProvider_ReturnsMatch()
    {
        var online = new Mock<IEpisodeProvider>();
        online.Setup(p => p.Name).Returns("TMDb");
        online.Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SearchResult> { new("Show", 1) });
        online.Setup(p => p.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("Show", 1, 1, "Pilot")]);
        online.Setup(p => p.GetSeriesInfoAsync(It.IsAny<SearchResult>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo("Show", "1", null, null, null, null, null, []));

        var chain = new MetadataProviderChain(
            Array.Empty<IMovieProvider>(),
            new[] { online.Object });

        var result = await chain.MatchEpisodeAsync(@"C:\Show.S01E01.mkv", 0.90f, MediaType.TvSeries);
        result.IsMatch.Should().BeTrue();
        result.ProviderSource.Should().Be("TMDb");
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task MatchEpisodeAsync_MultipleExactSeries_PreservesAmbiguity()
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
                It.Is<SearchResult>(series => series.Id == 1001),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "The Office", "1001", null, null, null, null, null, [],
                StartDate: new SimpleDate(2001, 1, 1)));
        provider.Setup(p => p.GetSeriesInfoAsync(
                It.Is<SearchResult>(series => series.Id == 2002),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "The Office", "2002", null, null, null, null, null, [],
                StartDate: new SimpleDate(2005, 1, 1)));
        var chain = new MetadataProviderChain(
            Array.Empty<IMovieProvider>(),
            [provider.Object]);

        var result = await chain.MatchEpisodeAsync(
            "The.Office.S01E01.mkv",
            0.90f,
            MediaType.TvSeries);

        result.IsAmbiguous.Should().BeTrue();
        result.IsApplyReady.Should().BeFalse();
        result.Episode.Should().BeNull();
        result.Candidates.Should().HaveCount(2);
        result.Candidates!.Select(candidate => candidate.ProviderId)
            .Should().BeEquivalentTo(["1001", "2002"]);
    }
}
