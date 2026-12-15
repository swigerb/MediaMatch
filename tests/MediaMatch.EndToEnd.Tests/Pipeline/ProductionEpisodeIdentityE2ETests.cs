using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.EndToEnd.Tests.Fixtures;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

public sealed class ProductionEpisodeIdentityE2ETests
{
    [Fact]
    public async Task ForcedMovie_EpisodeFilenameAndMovieNfo_NeverQueriesEpisodeProvider()
    {
        using var temp = new TempDirectoryFixture();
        var filePath = temp.CreateFile("Breaking.Bad.S01E01.mkv");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(filePath, ".nfo"),
            "<movie><title>Movie 2020</title><year>2020</year><tmdbid>2020</tmdbid></movie>");
        var tvMaze = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        tvMaze.SetupGet(provider => provider.Name).Returns("TVMaze");
        var nfo = new NfoMetadataProvider();
        var pipeline = new MatchingPipeline([tvMaze.Object], [nfo]);

        var result = await pipeline.ProcessAsync(
            filePath,
            new MatchingOptions(MediaType.Movie));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.Movie);
        result.Movie!.Name.Should().Be("Movie 2020");
        result.Movie.Year.Should().Be(2020);
        result.ProviderSource.Should().Be("NFO");
        tvMaze.Verify(
            provider => provider.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        tvMaze.Verify(
            provider => provider.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ForcedEpisode_MovieFilenameAndCanonicalEpisodeNfo_ProducesExactEpisode()
    {
        using var temp = new TempDirectoryFixture();
        var filePath = temp.CreateFile("The.Movie.2020.mkv");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(filePath, ".nfo"),
            """
            <episodedetails>
              <showtitle>Series Override</showtitle>
              <season>1</season>
              <episode>1</episode>
              <title>Pilot</title>
            </episodedetails>
            """);
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        movieProvider.SetupGet(provider => provider.Name).Returns("TMDb");
        var nfo = new NfoMetadataProvider();
        var pipeline = new MatchingPipeline([nfo], [movieProvider.Object]);

        var result = await pipeline.ProcessAsync(
            filePath,
            new MatchingOptions(MediaType.TvSeries));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.TvSeries);
        result.Episode!.SeriesName.Should().Be("Series Override");
        result.Episode.Season.Should().Be(1);
        result.Episode.EpisodeNumber.Should().Be(1);
        result.ProviderSource.Should().Be("NFO");
        movieProvider.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ForcedEpisode_PreservesDetectedAnimeWithinEpisodeDomain()
    {
        using var temp = new TempDirectoryFixture();
        var filePath = temp.CreateFile("[SubGroup] One.Piece.S01E02.1080p.mkv");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(filePath, ".nfo"),
            "<episodedetails><showtitle>One Piece</showtitle><season>1</season><episode>2</episode><title>Buggy</title></episodedetails>");
        var nfo = new NfoMetadataProvider();
        var pipeline = new MatchingPipeline([nfo], []);

        var result = await pipeline.ProcessAsync(
            filePath,
            new MatchingOptions(MediaType.TvSeries));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.Anime);
        result.Episode!.SeriesName.Should().Be("One Piece");
        result.Episode.EpisodeNumber.Should().Be(2);
    }

    [Fact]
    public async Task BatchWithMovieOverrideAndReplacement_PreservesBothOptions()
    {
        using var temp = new TempDirectoryFixture();
        var filePath = temp.CreateFile("The.Matrixx.S01E02.1999.mkv");
        var tvMaze = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        tvMaze.SetupGet(provider => provider.Name).Returns("TVMaze");
        var tmdb = new Mock<IMovieProvider>(MockBehavior.Strict);
        tmdb.SetupGet(provider => provider.Name).Returns("TMDb");
        tmdb.Setup(provider => provider.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        tmdb.Setup(provider => provider.GetMovieInfoAsync(
                It.Is<Movie>(movie => movie.TmdbId == 603),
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
        var pipeline = new MatchingPipeline([tvMaze.Object], [tmdb.Object]);

        var results = await pipeline.ProcessBatchAsync(
            [filePath],
            new MatchingOptions(
                MediaType.Movie,
                parsedMetadata: new ParsedMetadataTransformOptions(
                    [ReplacementRule.Parse("Matrixx=Matrix")])));

        results.Should().ContainSingle();
        results[0].IsApplyReady.Should().BeTrue();
        results[0].Movie!.Name.Should().Be("The Matrix");
        results[0].Movie!.Year.Should().Be(1999);
        tmdb.Verify(
            provider => provider.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()),
            Times.Once);
        tvMaze.Verify(
            provider => provider.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ForcedEpisode_MissingEpisodeIdentity_RemainsReviewOnlyWithoutRemoteGuessing()
    {
        using var temp = new TempDirectoryFixture();
        var filePath = temp.CreateFile("Movie.Shaped.Name.mkv");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(filePath, ".nfo"),
            "<episodedetails><showtitle>Unknown Series</showtitle><title>Incomplete</title></episodedetails>");
        var tvMaze = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        tvMaze.SetupGet(provider => provider.Name).Returns("TVMaze");
        var nfo = new NfoMetadataProvider();
        var pipeline = new MatchingPipeline([nfo, tvMaze.Object], []);

        var result = await pipeline.ProcessAsync(
            filePath,
            new MatchingOptions(MediaType.TvSeries));

        result.IsMatch.Should().BeFalse();
        result.IsApplyReady.Should().BeFalse();
        result.IsAmbiguous.Should().BeFalse();
        tvMaze.Verify(
            provider => provider.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task DailyDate_ProductionCompositionAndTvdbFixture_ProducesExactPreview()
    {
        using var temp = new TempDirectoryFixture();
        var filePath = temp.CreateFile(
            Path.Combine("Wrong Show", "Season 09", "Daily.Show.2026-12-12.mkv"));
        using var services = CreateProductionComposition(
            temp,
            "Daily Show",
            [
                EpisodeFixture(18, 100, "First Broadcast", "2026-12-11"),
                EpisodeFixture(18, 101, "Second Broadcast", "2026-12-12")
            ],
            "2026-01-01");

        var match = await services.GetRequiredService<IMatchingPipeline>().ProcessAsync(filePath);
        var previews = await services.GetRequiredService<IRenamePreviewService>().PreviewAsync(
            [filePath],
            "{n} - {s00e00} - {t}");

        match.IsApplyReady.Should().BeTrue();
        match.Episode!.Season.Should().Be(18);
        match.Episode.EpisodeNumber.Should().Be(101);
        match.Episode.AirDate.Should().Be(new SimpleDate(2026, 12, 12));
        previews.Should().ContainSingle();
        previews[0].Success.Should().BeTrue();
        previews[0].NewPath.Should().Be(
            Path.Combine(
                temp.RootPath,
                "Wrong Show",
                "Season 09",
                "Daily Show - S18E101 - Second Broadcast.mkv"));
    }

    [Fact]
    public async Task BoundedFolderHint_ProductionCompositionAndTvdbFixture_ProducesExactPreview()
    {
        using var temp = new TempDirectoryFixture();
        var filePath = temp.CreateFile(
            Path.Combine("Show", "Season 02", "03.mkv"));
        using var services = CreateProductionComposition(
            temp,
            "Show",
            [EpisodeFixture(2, 3, "Third Episode", "2026-05-03")],
            "2026-01-01");

        var match = await services.GetRequiredService<IMatchingPipeline>().ProcessAsync(filePath);
        var previews = await services.GetRequiredService<IRenamePreviewService>().PreviewAsync(
            [filePath],
            "{n} - {s00e00} - {t}");

        match.IsApplyReady.Should().BeTrue();
        match.Episode!.Season.Should().Be(2);
        match.Episode.EpisodeNumber.Should().Be(3);
        previews.Should().ContainSingle();
        previews[0].Success.Should().BeTrue();
        previews[0].NewPath.Should().Be(
            Path.Combine(
                temp.RootPath,
                "Show",
                "Season 02",
                "Show - S02E03 - Third Episode.mkv"));
    }

    [Fact]
    public async Task DailyDate_ResolvedFromProductionDi_MatchesExactAirDate()
    {
        var provider = new FixtureEpisodeProvider(
            "Daily Show",
            42,
            [
                Episode("Daily Show", 18, 100, new SimpleDate(2026, 12, 11)),
                Episode("Daily Show", 18, 101, new SimpleDate(2026, 12, 12))
            ]);
        var pipeline = CreatePipeline(provider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Wrong Show", "Season 09", "Daily.Show.2026-12-12.mkv"));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.TvSeries);
        result.Episode!.EpisodeNumber.Should().Be(101);
        provider.SearchQueries.Should().Equal("Daily Show");
    }

    [Fact]
    public async Task DailyDate_TwoPartsOnSameAirDate_ReturnsNoMatch()
    {
        var provider = CreateSameDateTwoPartProvider();
        var pipeline = CreatePipeline(provider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Wrong Show", "Season 09", "Daily.Show.2026-12-12.mkv"));

        result.IsMatch.Should().BeFalse();
        result.IsApplyReady.Should().BeFalse();
        result.Episode.Should().BeNull();
        provider.SearchQueries.Should().Equal("Daily Show");
    }

    [Fact]
    public async Task NumericEpisode_InExactParentSeasonLayout_MatchesFolderHint()
    {
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            7,
            [Episode("Example Show", 2, 3)]);
        var pipeline = CreatePipeline(provider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Example Show", "Season 02", "03.mkv"));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.Season.Should().Be(2);
        result.Episode.EpisodeNumber.Should().Be(3);
        provider.SearchQueries.Should().Equal("Example Show");
    }

    [Fact]
    public async Task ExplicitFilenameIdentity_OverridesConflictingSeasonFolder()
    {
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            7,
            [
                Episode("Example Show", 2, 3),
                Episode("Example Show", 9, 3)
            ]);
        var pipeline = CreatePipeline(provider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Example Show", "Season 09", "Example.Show.S02E03.mkv"));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.Season.Should().Be(2);
        result.Episode.EpisodeNumber.Should().Be(3);
    }

    [Fact]
    public async Task ExactSelection_DailyDate_MatchesSeriesWithoutCallingMovieProvider()
    {
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        var provider = new FixtureEpisodeProvider(
            "Daily Show",
            42,
            [
                Episode("Daily Show", 18, 100, new SimpleDate(2026, 12, 11)),
                Episode("Daily Show", 18, 101, new SimpleDate(2026, 12, 12))
            ]);
        var pipeline = CreatePipeline(provider, movieProvider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Daily Show", "Season 09", "Daily.Show.2026-12-12.mkv"),
            ExactSelection("Daily Show"));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.AirDate.Should().Be(new SimpleDate(2026, 12, 12));
        result.EndEpisode.Should().BeNull();
        VerifyNoMovieCalls(movieProvider);
    }

    [Fact]
    public async Task ExactSelection_DailyDateWithTwoPartsOnSameAirDate_ReturnsNoMatch()
    {
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        var provider = CreateSameDateTwoPartProvider();
        var pipeline = CreatePipeline(provider, movieProvider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Daily Show", "Season 09", "Daily.Show.2026-12-12.mkv"),
            ExactSelection("Daily Show"));

        result.IsMatch.Should().BeFalse();
        result.IsApplyReady.Should().BeFalse();
        result.Episode.Should().BeNull();
        provider.SearchQueries.Should().BeEmpty();
        VerifyNoMovieCalls(movieProvider);
    }

    [Fact]
    public async Task ExactSelection_BoundedFolderHint_MatchesSeriesWithoutCallingMovieProvider()
    {
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            42,
            [Episode("Example Show", 2, 3)]);
        var pipeline = CreatePipeline(provider, movieProvider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Example Show", "Season 02", "03.mkv"),
            ExactSelection("Example Show"));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.Season.Should().Be(2);
        result.Episode.EpisodeNumber.Should().Be(3);
        VerifyNoMovieCalls(movieProvider);
    }

    [Fact]
    public async Task ExactSelection_ExplicitFilenameIdentity_WinsOverConflictingFolder()
    {
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            42,
            [
                Episode("Example Show", 2, 3),
                Episode("Example Show", 9, 3)
            ]);
        var pipeline = CreatePipeline(provider, movieProvider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Example Show", "Season 09", "Example.Show.S02E03.mkv"),
            ExactSelection("Example Show"));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.Season.Should().Be(2);
        result.Episode.EpisodeNumber.Should().Be(3);
        VerifyNoMovieCalls(movieProvider);
    }

    [Fact]
    public async Task ExactSelection_DuplicateSeasonEpisode_ReturnsNoMatch()
    {
        var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            42,
            [
                Episode("Example Show", 2, 3),
                Episode("Example Show", 2, 3)
            ]);
        var pipeline = CreatePipeline(provider, movieProvider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Example Show", "Season 09", "Example.Show.S02E03.mkv"),
            ExactSelection("Example Show"));

        result.IsMatch.Should().BeFalse();
        result.IsApplyReady.Should().BeFalse();
        result.Episode.Should().BeNull();
        provider.SearchQueries.Should().BeEmpty();
        VerifyNoMovieCalls(movieProvider);
    }

    [Theory]
    [InlineData("Extras")]
    [InlineData("Season 02")]
    public async Task NumericEpisode_OutsideExactParentSeasonShape_DoesNotQueryProvider(
        string finalDirectory)
    {
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            7,
            [Episode("Example Show", 2, 3)]);
        var pipeline = CreatePipeline(provider);
        var fileName = string.Equals(
            finalDirectory,
            "Extras",
            StringComparison.Ordinal)
            ? Path.Combine("Example Show", "Season 02", finalDirectory, "03.mkv")
            : Path.Combine("Example Show", finalDirectory, "03.1080p.mkv");

        var result = await pipeline.ProcessAsync(fileName);

        result.IsApplyReady.Should().BeFalse();
        provider.SearchQueries.Should().BeEmpty();
    }

    private static ServiceProvider CreateProductionComposition(
            TempDirectoryFixture temp,
            string seriesName,
            IReadOnlyList<string> episodeFixtures,
            string firstAired)
    {
        var handler = new TvdbFixtureHandler(
            seriesName,
            episodeFixtures,
            firstAired);
        var settings = new AppSettings();
        settings.ApiKeys.TvdbApiKey = "offline-fixture-key";
        var config = new ApiConfiguration
        {
            TvdbApiKey = "offline-fixture-key",
            TvdbBaseUrl = "https://fixture.invalid/v4",
            TvdbPin = "",
            Language = "en-US",
            CacheTtlMinutes = 60,
            MaxRetries = 0
        };

        var services = new ServiceCollection();
        services.AddHttpClient(ProviderHttpClientNames.Tvdb)
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        services.AddMediaMatchInfrastructure(
            config: config,
            appSettings: settings,
            persistentCacheDirectory: temp.RootPath);
        services.AddSingleton<IExpressionEngine, ScribanExpressionEngine>();
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        services.AddSingleton<IRenamePreviewService, RenamePreviewService>();

        return services.BuildServiceProvider();
    }

    private static string EpisodeFixture(
        int season,
        int episode,
        string title,
        string aired) =>
        $$"""{"seasonNumber":{{season}},"number":{{episode}},"name":"{{title}}","aired":"{{aired}}","absoluteNumber":{{episode}}}""";

    private sealed class TvdbFixtureHandler : HttpMessageHandler
    {
        private readonly string _seriesName;
        private readonly IReadOnlyList<string> _episodes;
        private readonly string _firstAired;

        public TvdbFixtureHandler(
            string seriesName,
            IReadOnlyList<string> episodes,
            string firstAired)
        {
            _seriesName = seriesName;
            _episodes = episodes;
            _firstAired = firstAired;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var json = url.Contains("/login", StringComparison.Ordinal)
                ? """{"status":"success","data":{"token":"offline-fixture-token"}}"""
                : url.Contains("/search", StringComparison.Ordinal)
                    ? "{\"status\":\"success\",\"data\":[{\"tvdb_id\":\"42\",\"name\":\"" + _seriesName + "\",\"aliases\":[]}]}"
                    : url.Contains("/episodes/", StringComparison.Ordinal)
                        ? "{\"status\":\"success\",\"data\":{\"episodes\":[" + string.Join(",", _episodes) + "]}}"
                        : url.Contains("/extended", StringComparison.Ordinal)
                            ? "{\"status\":\"success\",\"data\":{\"name\":\"" + _seriesName + "\",\"firstAired\":\"" + _firstAired + "\",\"genres\":[],\"aliases\":[]}}"
                            : throw new InvalidOperationException($"Unexpected offline TVDB request: {url}");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    private static IMatchingPipeline CreatePipeline(FixtureEpisodeProvider provider)
        => CreateConcretePipeline(provider);

    private static MatchingPipeline CreatePipeline(
        FixtureEpisodeProvider provider,
        Mock<IMovieProvider> movieProvider) =>
        CreateConcretePipeline(provider, movieProvider.Object);

    private static MatchingPipeline CreateConcretePipeline(
        FixtureEpisodeProvider provider,
        IMovieProvider? movieProvider = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AppSettings { EnableOpportunisticMode = false });
        services.AddSingleton<IEpisodeProvider>(provider);
        if (movieProvider is not null)
            services.AddSingleton(movieProvider);
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        return (MatchingPipeline)services.BuildServiceProvider()
            .GetRequiredService<IMatchingPipeline>();
    }

    private static MatchSelection ExactSelection(string title) =>
        new("Fixture TV", providerId: "42", title: title);

    private static FixtureEpisodeProvider CreateSameDateTwoPartProvider() =>
        new(
            "Daily Show",
            42,
            [
                Episode("Daily Show", 18, 100, new SimpleDate(2026, 12, 12)),
                Episode("Daily Show", 18, 101, new SimpleDate(2026, 12, 12))
            ]);

    private static void VerifyNoMovieCalls(Mock<IMovieProvider> provider) =>
        provider.VerifyNoOtherCalls();

    private static Episode Episode(
        string series,
        int season,
        int episode,
        SimpleDate? airDate = null) =>
        new(series, season, episode, $"Episode {episode}", AirDate: airDate);
}
