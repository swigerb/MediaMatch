using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Core.Enums;

namespace MediaMatch.Application.Tests.Detection;

public sealed class ReleaseInfoParserTests
{
    private readonly ReleaseInfoParser _parser = new();

    // ── Season / Episode parsing ────────────────────────────────────────

    [Theory]
    [InlineData("Game.of.Thrones.S01E02.720p.BluRay.mkv", 1, 2)]
    [InlineData("S01E01.mkv", 1, 1)]
    [InlineData("show.S12E24.mkv", 12, 24)]
    [InlineData("show.s3e5.hdtv.mkv", 3, 5)]
    public void ParseSeasonEpisode_SxxExx_ExtractsCorrectly(string fileName, int season, int episode)
    {
        var result = _parser.ParseSeasonEpisode(fileName);

        result.Should().NotBeNull();
        result!.Season.Should().Be(season);
        result.Episode.Should().Be(episode);
    }

    [Fact]
    public void ParseSeasonEpisode_NxNN_Format()
    {
        var result = _parser.ParseSeasonEpisode("the.office.1x03.hdtv.avi");

        result.Should().NotBeNull();
        result!.Season.Should().Be(1);
        result.Episode.Should().Be(3);
    }

    [Fact]
    public void ParseSeasonEpisode_AbsoluteNumber()
    {
        var result = _parser.ParseSeasonEpisode("Naruto Shippuden Episode 42.mkv");

        result.Should().NotBeNull();
        result!.AbsoluteNumber.Should().Be(42);
    }

    [Theory]
    [InlineData("Cowboy Bebop - 05.mkv", 5)]
    [InlineData("[Group] Cowboy Bebop - 01v2.mkv", 1)]
    [InlineData("Cowboy Bebop E105.mkv", 105)]
    public void ParseSeasonEpisode_AnimeAbsoluteConventions_ExtractNumber(
        string fileName,
        int expected)
    {
        var result = _parser.ParseSeasonEpisode(fileName);

        result.Should().NotBeNull();
        result!.AbsoluteNumber.Should().Be(expected);
        _parser.CleanTitle(fileName).Should().Be("Cowboy Bebop");
    }

    [Fact]
    public void ParseSeasonEpisode_AnimeAbsoluteRange_PreservesEndEpisode()
    {
        var result = _parser.ParseSeasonEpisode("One Piece - 105-106.mkv");

        result.Should().NotBeNull();
        result!.AbsoluteNumber.Should().Be(105);
        result.EndEpisode.Should().Be(106);
    }

    [Fact]
    public void ParseSeasonEpisode_MultiEpisode_SetsEndEpisode()
    {
        var result = _parser.ParseSeasonEpisode("Breaking.Bad.S05E01E02.1080p.mkv");

        result.Should().NotBeNull();
        result!.Season.Should().Be(5);
        result.Episode.Should().Be(1);
        result.EndEpisode.Should().Be(2);
    }

    [Fact]
    public void ParseSeasonEpisode_NoMatch_ReturnsNull()
    {
        _parser.ParseSeasonEpisode("no-media-info.txt").Should().BeNull();
    }

    [Fact]
    public void ParseSeasonEpisode_EmptyString_ReturnsNull()
    {
        _parser.ParseSeasonEpisode("").Should().BeNull();
    }

    [Fact]
    public void ParseSeasonEpisode_WithoutExtension_StillWorks()
    {
        var result = _parser.ParseSeasonEpisode("S01E02");

        result.Should().NotBeNull();
        result!.Season.Should().Be(1);
        result.Episode.Should().Be(2);
    }

    [Theory]
    [InlineData("Attack on Titan Season 2 - 05.mkv", 2, 5)]
    [InlineData("Attack on Titan S02 - 05.mkv", 2, 5)]
    [InlineData("Attack on Titan Season 2 Episode 5.mkv", 2, 5)]
    public void ParseSeasonEpisode_SeasonForms_ExtractIdentityAndCleanTitle(
        string fileName,
        int expectedSeason,
        int expectedEpisode)
    {
        var result = _parser.ParseSeasonEpisode(fileName);

        result.Should().NotBeNull();
        result!.Season.Should().Be(expectedSeason);
        result.Episode.Should().Be(expectedEpisode);
        result.AbsoluteNumber.Should().BeNull();
        _parser.CleanTitle(fileName).Should().Be("Attack on Titan");
    }

    [Fact]
    public void ParseSeasonEpisode_WordPrefixedDashNumber_DoesNotParseSeasonForm()
    {
        var result = _parser.ParseSeasonEpisode("Kids2 - 05.mkv");

        result.Should().NotBeNull();
        result!.Season.Should().NotBe(2);
        result.AbsoluteNumber.Should().Be(5);
    }

    // ── Year parsing ────────────────────────────────────────────────────

    [Theory]
    [InlineData("Inception (2010).mkv", 2010)]
    [InlineData("The.Matrix.1999.BluRay.mkv", 1999)]
    public void ParseYear_ExtractsCorrectYear(string fileName, int expectedYear)
    {
        _parser.ParseYear(fileName).Should().Be(expectedYear);
    }

    [Fact]
    public void ParseYear_AmbiguousTitle_PicksReleaseYear()
    {
        // Year at end of filename (before extension) needs a trailing delimiter.
        // "2001.A.Space.Odyssey.1968.mkv" → after stripping extension → "2001.A.Space.Odyssey.1968"
        // The "1968" has no trailing delimiter after stripping, so the regex won't match.
        // This is a known limitation; wrap year in parens for reliable parsing.
        var result = _parser.ParseYear("2001.A.Space.Odyssey.(1968).mkv");
        result.Should().Be(1968);
    }

    [Fact]
    public void ParseYear_YearAtEnd_WithoutTrailingDelimiter_ExtractsYear()
    {
        _parser.ParseYear("2001.A.Space.Odyssey.1968.mkv").Should().Be(1968);
    }

    [Fact]
    public void ParseYear_NoYear_ReturnsNull()
    {
        _parser.ParseYear("random.file.mkv").Should().BeNull();
    }

    // ── Quality parsing ─────────────────────────────────────────────────

    [Theory]
    [InlineData("movie.2160p.UHD.mkv", VideoQuality.UHD4K)]
    [InlineData("movie.4K.mkv", VideoQuality.UHD4K)]
    [InlineData("movie.1080p.BluRay.mkv", VideoQuality.HD1080p)]
    [InlineData("movie.720p.mkv", VideoQuality.HD720p)]
    [InlineData("movie.480p.mkv", VideoQuality.SD)]
    public void ParseVideoQuality_IdentifiesCorrectQuality(string fileName, VideoQuality expected)
    {
        _parser.ParseVideoQuality(fileName).Should().Be(expected);
    }

    [Fact]
    public void ParseVideoQuality_NoQualityInfo_ReturnsUnknown()
    {
        _parser.ParseVideoQuality("no-media-info.txt").Should().Be(VideoQuality.Unknown);
    }

    // ── Video source parsing ────────────────────────────────────────────

    [Theory]
    [InlineData("movie.BluRay.mkv", "BluRay")]
    [InlineData("movie.WEB-DL.mkv", "WEB-DL")]
    [InlineData("movie.HDTV.mkv", "HDTV")]
    [InlineData("movie.DVDRip.mkv", "DVD")]
    public void ParseVideoSource_IdentifiesCorrectSource(string fileName, string expected)
    {
        _parser.ParseVideoSource(fileName).Should().Be(expected);
    }

    [Fact]
    public void ParseVideoSource_NoSource_ReturnsNull()
    {
        _parser.ParseVideoSource("plain.mkv").Should().BeNull();
    }

    // ── Clean title extraction ──────────────────────────────────────────

    [Fact]
    public void CleanTitle_TvShow_ExtractsSeriesName()
    {
        _parser.CleanTitle("Game.of.Thrones.S01E02.720p.BluRay.x264-GROUP.mkv")
            .Should().Be("Game of Thrones");
    }

    [Fact]
    public void CleanTitle_Movie_ExtractsMovieName()
    {
        _parser.CleanTitle("The.Matrix.1999.1080p.BluRay.mkv")
            .Should().Be("The Matrix");
    }

    [Fact]
    public void CleanTitle_EmptyString_ReturnsEmpty()
    {
        _parser.CleanTitle("").Should().BeEmpty();
    }

    [Fact]
    public void CleanTitle_DotsConvertedToSpaces()
    {
        var result = _parser.CleanTitle("some.show.name.S01E01.mkv");
        result.Should().NotContain(".");
    }

    // ── Release group ───────────────────────────────────────────────────

    [Fact]
    public void ParseReleaseGroup_DashFormat_ExtractsGroup()
    {
        _parser.ParseReleaseGroup("movie.720p.BluRay-SPARKS.mkv")
            .Should().Be("SPARKS");
    }

    [Fact]
    public void ParseReleaseGroup_BracketFormat_ExtractsGroup()
    {
        _parser.ParseReleaseGroup("[SubGroup] Anime Title - 01.mkv")
            .Should().Be("SubGroup");
    }

    [Fact]
    public void ParseReleaseGroup_NoGroup_ReturnsNull()
    {
        _parser.ParseReleaseGroup("plain movie name.mkv").Should().BeNull();
    }

    // ── Video codec ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("movie.x264.mkv", "H.264")]
    [InlineData("movie.x265.mkv", "H.265")]
    [InlineData("movie.HEVC.mkv", "H.265")]
    public void ParseVideoCodec_IdentifiesCodec(string fileName, string expected)
    {
        _parser.ParseVideoCodec(fileName).Should().Be(expected);
    }

    // ── Audio codec ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("movie.AAC.mkv", "AAC")]
    [InlineData("movie.DTS.mkv", "DTS")]
    [InlineData("movie.AC3.mkv", "AC3")]
    public void ParseAudioCodec_IdentifiesCodec(string fileName, string expected)
    {
        _parser.ParseAudioCodec(fileName).Should().Be(expected);
    }

    // ── Full parse ──────────────────────────────────────────────────────

    [Fact]
    public void Parse_FullFileName_ReturnsCompleteReleaseInfo()
    {
        var result = _parser.Parse("Game.of.Thrones.S01E02.720p.BluRay.x264-GROUP.mkv");

        result.OriginalFileName.Should().Be("Game.of.Thrones.S01E02.720p.BluRay.x264-GROUP.mkv");
        result.CleanTitle.Should().Be("Game of Thrones");
        result.SeasonEpisode.Should().NotBeNull();
        result.SeasonEpisode!.Season.Should().Be(1);
        result.SeasonEpisode.Episode.Should().Be(2);
        result.Quality.Should().Be(VideoQuality.HD720p);
        result.VideoSource.Should().Be("BluRay");
        result.VideoCodec.Should().Be("H.264");
        result.ReleaseGroup.Should().Be("GROUP");
    }

    [Fact]
    public void Parse_EmptyString_HandlesGracefully()
    {
        var result = _parser.Parse("");

        result.Should().NotBeNull();
        result.OriginalFileName.Should().BeEmpty();
        result.Quality.Should().Be(VideoQuality.Unknown);
        result.SeasonEpisode.Should().BeNull();
    }

    // ── Additional multi-episode parsing ─────────────────────────

    [Theory]
    [InlineData("Show.S01E01-S01E03.mkv", 1, 1, 3)]
    [InlineData("Show.S02E05-S02E08.mkv", 2, 5, 8)]
    public void ParseSeasonEpisode_CrossReferenceRange_MatchesCorrectly(
        string fileName, int season, int startEp, int endEp)
    {
        var result = _parser.ParseSeasonEpisode(fileName);
        result.Should().NotBeNull();
        result!.Season.Should().Be(season);
        result.Episode.Should().Be(startEp);
        result.EndEpisode.Should().Be(endEp);
    }

    [Theory]
    [InlineData("Show.S01E01E02.mkv", 1, 1, 2)]
    [InlineData("Show.S03E10E11.mkv", 3, 10, 11)]
    public void ParseSeasonEpisode_ConsecutiveEpisodes_MatchesCorrectly(
        string fileName, int season, int startEp, int endEp)
    {
        var result = _parser.ParseSeasonEpisode(fileName);
        result.Should().NotBeNull();
        result!.Season.Should().Be(season);
        result.Episode.Should().Be(startEp);
        result.EndEpisode.Should().Be(endEp);
    }

    [Theory]
    [InlineData("Show.S01E01-E05.mkv", 1, 1, 5)]
    [InlineData("Show.S02E03-E06.mkv", 2, 3, 6)]
    public void ParseSeasonEpisode_DashRangeEpisodes_MatchesCorrectly(
        string fileName, int season, int startEp, int endEp)
    {
        var result = _parser.ParseSeasonEpisode(fileName);
        result.Should().NotBeNull();
        result!.Season.Should().Be(season);
        result.Episode.Should().Be(startEp);
        result.EndEpisode.Should().Be(endEp);
    }

    [Theory]
    [InlineData("Movie.HDR10.mkv", "HDR10")]
    [InlineData("Movie.HLG.mkv", "HLG")]
    [InlineData("Movie.HDR.mkv", "HDR10")]
    public void ParseHdrFormat_ValidFormats_ReturnsExpected(string fileName, string expected)
    {
        _parser.ParseHdrFormat(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("Movie.DoVi P5.mkv", "DoVi P5")]
    [InlineData("Movie.DoVi P7.mkv", "DoVi P7")]
    [InlineData("Movie.DV.mkv", "DV")]
    [InlineData("Movie.DoVi.mkv", "DV")]
    [InlineData("Movie.DolbyVision.mkv", "DV")]
    public void ParseDolbyVision_ValidFormats_ReturnsExpected(string fileName, string expected)
    {
        _parser.ParseDolbyVision(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("Movie.7.1.mkv", "7.1")]
    [InlineData("Movie.5.1.mkv", "5.1")]
    public void ParseAudioChannels_ValidChannels_ReturnsExpected(string fileName, string expected)
    {
        _parser.ParseAudioChannels(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("Movie.10bit.mkv", "10bit")]
    public void ParseBitDepth_10bit_Detected(string fileName, string expected)
    {
        _parser.ParseBitDepth(fileName).Should().Be(expected);
    }

    [Fact]
    public void ParseBitDepth_NoBitDepth_ReturnsNull()
    {
        _parser.ParseBitDepth("Movie.mkv").Should().BeNull();
    }

    // ── Video source additional tests ────────────────────────────

    [Theory]
    [InlineData("Movie.Blu-Ray.mkv", "BluRay")]
    [InlineData("Movie.WEBRip.mkv", "WEB-DL")]
    [InlineData("Movie.HDRip.mkv", "HDRip")]
    [InlineData("Movie.CAM.mkv", "CAM")]
    [InlineData("Movie.TELESYNC.mkv", "TELESYNC")]
    public void ParseVideoSource_AdditionalFormats_DetectsCorrectly(string fileName, string expected)
    {
        _parser.ParseVideoSource(fileName).Should().Be(expected);
    }

    // ── Video codec additional tests ─────────────────────────────

    [Theory]
    [InlineData("Movie.AV1.mkv", "AV1")]
    [InlineData("Movie.VP9.mkv", "VP9")]
    [InlineData("Movie.H.264.mkv", "H.264")]
    public void ParseVideoCodec_AdditionalCodecs_DetectsCorrectly(string fileName, string expected)
    {
        _parser.ParseVideoCodec(fileName).Should().Be(expected);
    }

    // ── Audio codec additional tests ─────────────────────────────

    [Theory]
    [InlineData("Movie.FLAC.mkv", "FLAC")]
    [InlineData("Movie.MP3.mkv", "MP3")]
    [InlineData("Movie.TrueHD.mkv", "TrueHD")]
    public void ParseAudioCodec_AdditionalCodecs_DetectsCorrectly(string fileName, string expected)
    {
        _parser.ParseAudioCodec(fileName).Should().Be(expected);
    }

    // ── 8K quality ───────────────────────────────────────────────

    [Fact]
    public void ParseVideoQuality_8K_ReturnsUHD8K()
    {
        _parser.ParseVideoQuality("Movie.8K.mkv").Should().Be(VideoQuality.UHD8K);
    }

    // ── Season/Episode word format ───────────────────────────────

    [Fact]
    public void ParseSeasonEpisode_SeasonWordEpisodeWord()
    {
        var result = _parser.ParseSeasonEpisode("Show.Season 3 Episode 5.mkv");
        result.Should().NotBeNull();
        result!.Season.Should().Be(3);
        result.Episode.Should().Be(5);
    }

    // ── Absolute episode format ──────────────────────────────────

    [Fact]
    public void ParseSeasonEpisode_EpisodeWordAbsolute()
    {
        var result = _parser.ParseSeasonEpisode("Anime.Episode 42.mkv");
        result.Should().NotBeNull();
        result!.AbsoluteNumber.Should().Be(42);
    }

    // ── Episode range word format ────────────────────────────────

    [Theory]
    [InlineData("Show.Episode 1-3.mkv", 1, 3)]
    [InlineData("Show.Ep.05-07.mkv", 5, 7)]
    public void ParseSeasonEpisode_EpisodeWordRange_DetectsRange(
        string fileName, int startEp, int endEp)
    {
        var result = _parser.ParseSeasonEpisode(fileName);
        result.Should().NotBeNull();
        result!.Episode.Should().Be(startEp);
        result.EndEpisode.Should().Be(endEp);
    }

    // ── Parse full movie with all metadata ───────────────────────

    [Fact]
    public void Parse_4KMovie_AllFieldsPopulated()
    {
        var info = _parser.Parse("Inception.2010.2160p.BluRay.x265.DTS.10bit.HDR10.DoVi P5.7.1-SPARKS.mkv");

        info.CleanTitle.Should().Be("Inception");
        info.Year.Should().Be(2010);
        info.Quality.Should().Be(VideoQuality.UHD4K);
        info.VideoSource.Should().Be("BluRay");
        info.VideoCodec.Should().Be("H.265");
        info.AudioCodec.Should().Be("DTS");
        info.BitDepth.Should().Be("10bit");
        info.HdrFormat.Should().Be("HDR10");
        info.DolbyVision.Should().Be("DoVi P5");
        info.AudioChannels.Should().Be("7.1");
        info.ReleaseGroup.Should().Be("SPARKS");
    }

    [Theory]
    [InlineData("A.Complete.Unknown.1080p.mkv", "A Complete Unknown", null)]
    [InlineData("Blade.Runner.2049.2017.2160p.BluRay.mkv", "Blade Runner 2049", 2017)]
    [InlineData("Ocean's.Eleven2001.1080p.mkv", "Ocean's Eleven", 2001)]
    [InlineData("Top.Gun.-.Maverick.2022.2160p.mkv", "Top Gun - Maverick", 2022)]
    [InlineData("1917.mkv", "1917", null)]
    [InlineData("Movie.2010.1920x1080.mkv", "Movie", 2010)]
    [InlineData("Se7en.1995.mkv", "Se7en", 1995)]
    [InlineData("Apollo 13 (1995).mkv", "Apollo 13", 1995)]
    [InlineData("The.Complete.Unknown.2024.mkv", "The Complete Unknown", 2024)]
    [InlineData("Movie.Title.2020.mkv", "Movie Title", 2020)]
    public void Parse_ContextualTitles_PreservesLegitimateWordsAndReleaseYear(
        string fileName,
        string expectedTitle,
        int? expectedYear)
    {
        var info = _parser.Parse(fileName);

        info.CleanTitle.Should().Be(expectedTitle);
        info.Year.Should().Be(expectedYear);
    }

    [Fact]
    public void Parse_WesternDashNumber_DoesNotInferAbsoluteEpisodeIdentity()
    {
        var info = _parser.Parse("Brooklyn Nine-Nine - 101.mkv");

        info.CleanTitle.Should().Be("Brooklyn Nine-Nine - 101");
        info.SeasonEpisode.Should().BeNull();
    }

    [Theory]
    [InlineData("[Fansub] A Complete Unknown - 03 [1080p][AAC].mkv", "A Complete Unknown", 3)]
    [InlineData("[Group] Show.Name - 07v2.mkv", "Show Name", 7)]
    public void Parse_FansubEpisode_PreservesTitleAndAbsoluteIdentity(
        string fileName,
        string expectedTitle,
        int expectedEpisode)
    {
        var info = _parser.Parse(fileName);

        info.CleanTitle.Should().Be(expectedTitle);
        info.SeasonEpisode.Should().NotBeNull();
        info.SeasonEpisode!.Episode.Should().Be(expectedEpisode);
        info.SeasonEpisode.AbsoluteNumber.Should().Be(expectedEpisode);
    }
}
