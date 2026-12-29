using FluentAssertions;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Core.Matching;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Providers;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class MissingEpisodesServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly SimpleDate Aired = new(2020, 1, 1);

    private readonly Mock<IMediaMetadataProvider> _provider = new();
    private readonly ProviderFailureDiagnostics _failures = new();
    private string _providerId = "tmdb";

    public MissingEpisodesServiceTests()
    {
        _provider.Setup(item => item.SearchAsync(It.IsAny<MediaSearchQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    [Fact]
    public async Task FindAsync_GapInSeason_ListsOnlyTheMissingEpisode()
    {
        Show("Show", "1", Season(1, 4));

        var show = await FindOneAsync("Show/Season 1/Show - S01E01.mkv", "Show/Season 1/Show.S01E02.mkv", "Show/Season 1/Show 1x04.mkv");

        show.Status.Should().Be(MissingEpisodesStatus.HasGaps);
        Codes(show).Should().Equal("1x3");
        show.Seasons.Single().IsWholeSeason.Should().BeFalse();
    }

    [Theory]
    [InlineData("Show - S01E01-E03.mkv")]
    [InlineData("Show - S01E01E02E03.mkv")]
    [InlineData("Show - S01E01-S01E03.mkv")]
    [InlineData("Show - S01E01-03.mkv")]
    [InlineData("Show - S01E01+E02+E03.mkv")]
    [InlineData("Show.S01E01.E02.E03.1080p.mkv")]
    [InlineData("Show - 1x01-1x03.mkv")]
    [InlineData("Show - 1x01-03.mkv")]
    public async Task FindAsync_MultiEpisodeFile_OwnsEveryEpisodeInIt(string file)
    {
        Show("Show", "1", Season(1, 4));

        Codes(await FindOneAsync(file)).Should().Equal("1x4");
    }

    [Fact]
    public async Task FindAsync_ListedEpisodesWithGap_DoesNotOwnTheEpisodeBetween()
    {
        Show("Show", "1", Season(1, 3));

        Codes(await FindOneAsync("Show.S01E01E03.mkv")).Should().Equal("1x2");
    }

    [Fact]
    public async Task FindAsync_RangeAcrossSeasons_OwnsBothEnds()
    {
        Show("Show", "1", [.. Season(1, 3), .. Season(2, 3)]);

        Codes(await FindOneAsync("Show.S01E02-S02E01.mkv")).Should().Equal("1x1", "2x2", "2x3");
    }

    [Theory]
    [InlineData("Show.S01E01-720p.mkv")]
    [InlineData("Show.S01E01-10bit.mkv")]
    [InlineData("Show - S01E01 - 24 Hours.mkv")]
    public async Task FindAsync_NumberThatIsNotAnEpisode_IsNotOwned(string file)
    {
        Show("Show", "1", Season(1, 2));

        Codes(await FindOneAsync(file)).Should().Equal("1x2");
    }

    [Fact]
    public async Task FindAsync_EpisodesThatHaveNotAired_AreLeftOut()
    {
        Show("Show", "1",
            Ep(1, 1), Ep(1, 2) with { AirDate = null }, Ep(1, 3) with { AirDate = new(2026, 6, 14) },
            Ep(1, 4) with { AirDate = new(2026, 6, 15) }, Ep(1, 5) with { AirDate = new(2027, 1, 1) },
            Ep(1, 6) with { AirDate = null }, Ep(2, 1) with { AirDate = null });

        // Episode 2 has no date, but episode 3 has aired. Episode 6 is only announced.
        Codes(await FindOneAsync("Show.S01E01.mkv")).Should().Equal("1x2", "1x3");
    }

    [Fact]
    public async Task FindAsync_Specials_AreListedOnlyWhenAskedFor()
    {
        Show("Show", "1",
            Ep(1, 1), Special(1, "The Making Of"), Special(2, "Christmas Party"), Special(3, "Reunion Night"));
        string[] files = ["Show/Season 1/Show.S01E01.mkv", "Show/Specials/Show.S00E07.Christmas.Party.mkv", "Show/Specials/Show.S00E03.mkv"];

        (await FindOneAsync(files)).Status.Should().Be(MissingEpisodesStatus.Complete);

        var report = await FindAsync(files, specials: true);
        // The title wins over the number, because services number specials differently.
        Codes(report.Shows.Single()).Should().Equal("0x1");
    }

    [Fact]
    public async Task FindAsync_AbsoluteNumbersInFileNames_MapToSeasons()
    {
        Show("Anime", "1", [.. Season(1, 12), .. Season(2, 12)]);

        var files = Enumerable.Range(1, 24).Where(number => number != 14)
            .Select(number => $"[Group] Anime - {number:D2} [1080p].mkv").ToArray();

        Codes(await FindOneAsync(files)).Should().Equal("2x2");
    }

    [Fact]
    public async Task FindAsync_AbsoluteOrder_ReadsSeasonOneAsTheWholeShow()
    {
        Show("Anime", "1", [.. Season(1, 2), .. Season(2, 2)]);
        string[] files = ["Anime.S01E01.mkv", "Anime.S01E02.mkv", "Anime.S01E04.mkv"];

        Codes((await FindAsync(files, SortOrder.AbsoluteNumber)).Shows.Single()).Should().Equal("2x1");
    }

    [Fact]
    public async Task FindAsync_NumberInSeasonFolder_UsesThatSeason()
    {
        Show("Anime", "1", [.. Season(1, 2), .. Season(2, 3)]);

        Codes(await FindOneAsync(
            "Anime/Season 1/01.mkv", "Anime/Season 1/02 - Second.mkv",
            "Anime/Season 2/Anime - 01.mkv", "Anime/Season 2/Anime - 03.mkv")).Should().Equal("2x2");
    }

    [Fact]
    public async Task FindAsync_DvdOrder_AsksTheServiceForThatList()
    {
        _providerId = "tvdb";
        Show("Show", "1", SortOrder.DvdOrder, Ep(1, 1), Ep(1, 2));

        var report = await FindAsync(["Show.S01E01.mkv", "Show.S01E02.mkv"], SortOrder.DvdOrder);

        report.Shows.Single().Status.Should().Be(MissingEpisodesStatus.Complete);
    }

    [Fact]
    public async Task FindAsync_DvdOrderFromServiceWithoutIt_IsRefused()
    {
        var act = () => FindAsync(["Show.S01E01.mkv"], SortOrder.DvdOrder);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task FindAsync_FilesNumberedInAnotherOrder_AreReportedInsteadOfHidden()
    {
        Show("Show", "1", Season(1, 2));

        var show = await FindOneAsync("Show.S01E01.mkv", "Show.S01E02.mkv", "Show.S01E03.mkv");

        show.UnmatchedFiles.Should().ContainSingle().Which.Should().EndWith("Show.S01E03.mkv");
    }

    [Fact]
    public async Task FindAsync_NoFileFitsTheList_ListsNoGaps()
    {
        Show("Show", "1", Season(1, 3));

        var show = await FindOneAsync("Show.S07E01.mkv");

        show.Status.Should().Be(MissingEpisodesStatus.NumberingMismatch);
        show.Seasons.Should().BeEmpty();
    }

    [Fact]
    public async Task FindAsync_WholeSeasonMissing_IsMarked()
    {
        Show("Show", "1", [.. Season(1, 1), .. Season(2, 2)]);

        var season = (await FindOneAsync("Show.S01E01.mkv")).Seasons.Single();

        season.Season.Should().Be(2);
        season.IsWholeSeason.Should().BeTrue();
        season.Episodes.Should().HaveCount(2);
    }

    [Fact]
    public async Task FindAsync_DailyShow_MatchesByDate()
    {
        Show("Daily", "1",
            Ep(1, 1) with { AirDate = new(2024, 3, 4) }, Ep(1, 2) with { AirDate = new(2024, 3, 5) });

        Codes(await FindOneAsync("Daily.2024.03.05.1080p.mkv")).Should().Equal("1x1");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindAsync_ServiceIsDown_IsNeverReportedAsMissingEpisodes(bool whileListing)
    {
        if (whileListing)
        {
            Show("Show", "1", Season(1, 3));
            _provider.Setup(item => item.GetEpisodesAsync(
                    It.IsAny<MediaCandidate>(), It.IsAny<SortOrder>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("down"));
        }
        else
        {
            _provider.Setup(item => item.SearchAsync(It.IsAny<MediaSearchQuery>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("down"));
        }

        var show = await FindOneAsync("Show.S01E01.mkv");

        show.Status.Should().Be(MissingEpisodesStatus.ServiceUnavailable);
        show.MissingCount.Should().Be(0);
    }

    [Fact]
    public async Task FindAsync_ServiceAnswersWithPartialListAfterRateLimit_IsUnavailable()
    {
        Show("Show", "1", Season(1, 3));
        _provider.Setup(item => item.GetEpisodesAsync(
                It.IsAny<MediaCandidate>(), It.IsAny<SortOrder>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                _failures.RecordUnavailable("TMDB", System.Net.HttpStatusCode.TooManyRequests);
                return Task.FromResult<IReadOnlyList<Episode>>([Ep(1, 1), Ep(1, 2)]);
            });

        var show = await FindOneAsync("Show.S01E01.mkv");

        show.Status.Should().Be(MissingEpisodesStatus.ServiceUnavailable);
        show.Failure!.ProviderName.Should().Be("TMDB");
    }

    [Fact]
    public async Task FindAsync_UnknownShowAndEmptyList_AreToldApart()
    {
        Show("Listed", "1");

        var report = await FindAsync(["Listed.S01E01.mkv", "Unknown.S01E01.mkv"]);

        report.Shows.Select(show => (show.Name, show.Status)).Should().Equal(
            ("Listed", MissingEpisodesStatus.NoEpisodeList),
            ("Unknown", MissingEpisodesStatus.NotIdentified));
    }

    [Fact]
    public async Task FindAsync_ShowsWithTheSameName_AreToldApartByYearOrFiles()
    {
        Show("Office", "uk", Season(1, 2));
        Show("Office", "us", [.. Season(1, 2), .. Season(5, 2)]);
        _provider.Setup(item => item.SearchAsync(
                It.Is<MediaSearchQuery>(query => query.Title == "Office"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new MediaCandidate("uk", "Office", MediaKinds.TvEpisode, PremiereYear: 2001),
                new MediaCandidate("us", "Office", MediaKinds.TvEpisode, PremiereYear: 2005)
            ]);

        (await FindOneAsync("Office.S01E01.mkv", "Office.S05E01.mkv")).SeriesId.Should().Be("us");
        (await FindOneAsync("Office (2005)/Season 1/Office - S01E01.mkv")).SeriesId.Should().Be("us");
        var tie = await FindOneAsync("Office.S01E01.mkv");
        tie.SeriesId.Should().Be("uk");
        tie.IsNameAmbiguous.Should().BeTrue();
    }

    [Fact]
    public async Task FindAsync_IdInFolderName_IsUsedInsteadOfASearch()
    {
        Show("Real Name", "42", Season(1, 2));

        var show = await FindOneAsync("Odd Name {tmdb-42}/Season 01/S01E01.mkv");

        show.Name.Should().Be("Real Name");
        Codes(show).Should().Equal("1x2");
        _provider.Verify(item => item.SearchAsync(
            It.IsAny<MediaSearchQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FindAsync_FilesOfOneShowUnderTwoNames_AreComparedTogether()
    {
        Show("Mr. Robot", "1", Season(1, 3));

        Codes(await FindOneAsync("Mr. Robot (2015)/Season 1/S01E01.mkv", "Mr.Robot.S01E02.mkv"))
            .Should().Equal("1x3");
    }

    [Fact]
    public async Task FindAsync_OtherFiles_AreIgnoredOrNamed()
    {
        Show("Show", "1", Season(1, 2));

        var report = await FindAsync(
        [
            "Show/Season 1/S01E01.mkv", "Show/Season 1/S01E01.srt", "Show/Season 1/Second.mkv",
            "Show/Extras/Cast interview.mkv", "Heat (1995).mkv"
        ]);

        report.IgnoredFileCount.Should().Be(1);
        report.Shows.Single().UnmatchedFiles.Should().ContainSingle().Which.Should().EndWith("Second.mkv");
    }

    [Fact]
    public async Task ToCsv_TitleThatLooksLikeAFormula_IsNeutralized()
    {
        Show("Show, The", "1", Ep(1, 1), Ep(1, 2) with { Title = "=1+1" });

        var csv = MissingEpisodesExport.ToCsv(await FindAsync(["Show, The.S01E01.mkv"]));

        csv.Should().Be("show,season,episode,absolute,title,airDate,wholeSeason\r\n\"Show, The\",1,2,,'=1+1,2020-01-01,false\r\n");
    }

    private static Episode Ep(int season, int number) => new("Show", season, number, $"Part {number}", AirDate: Aired);

    private static Episode Special(int number, string title) => Ep(0, number) with { Title = title, Special = number };

    private static Episode[] Season(int season, int count) =>
        Enumerable.Range(1, count).Select(number => Ep(season, number)).ToArray();

    private static IEnumerable<string> Codes(MissingEpisodesShow show) =>
        show.Seasons.SelectMany(season => season.Episodes).Select(episode => $"{episode.Season}x{episode.EpisodeNumber}");

    private void Show(string title, string id, params Episode[] episodes) =>
        Show(title, id, SortOrder.Airdate, episodes);

    private void Show(string title, string id, SortOrder order, params Episode[] episodes)
    {
        var candidate = new MediaCandidate(id, title, MediaKinds.TvEpisode);
        _provider.Setup(item => item.SearchAsync(
                It.Is<MediaSearchQuery>(query => TitleSimilarity.Normalize(query.Title) == TitleSimilarity.Normalize(title)), It.IsAny<CancellationToken>()))
            .ReturnsAsync([candidate]);
        _provider.Setup(item => item.LookupByExternalIdAsync(
                It.IsAny<ExternalIdType>(), id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(candidate);
        _provider.Setup(item => item.GetEpisodesAsync(
                It.Is<MediaCandidate>(value => value.ProviderId == id), order, It.IsAny<CancellationToken>()))
            .ReturnsAsync(episodes);
    }

    private async Task<MissingEpisodesShow> FindOneAsync(params string[] files) =>
        (await FindAsync(files)).Shows.Should().ContainSingle().Subject;

    private Task<MissingEpisodesReport> FindAsync(
        string[] files,
        SortOrder order = SortOrder.Airdate,
        bool specials = false)
    {
        _provider.SetupGet(item => item.Id).Returns(_providerId);
        _provider.SetupGet(item => item.DisplayName).Returns("Service");
        var registry = new Mock<IMediaProviderRegistry>();
        registry.Setup(item => item.Find(_providerId)).Returns(_provider.Object);
        var clock = new Mock<TimeProvider>();
        clock.Setup(item => item.GetUtcNow()).Returns(Now);
        clock.SetupGet(item => item.LocalTimeZone).Returns(TimeZoneInfo.Utc);
        var root = Path.Combine(Path.GetTempPath(), "library");
        return new MissingEpisodesService(registry.Object, _failures, clock.Object)
            .FindAsync(new MissingEpisodesRequest(
                files.Select(file => Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar))).ToArray(),
                _providerId, order, specials));
    }
}
