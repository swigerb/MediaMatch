using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class RenamePreviewServerTokenTests
{
    private static readonly string Source =
        Path.Combine(Path.GetTempPath(), "mediamatch-tokens", "Heat.1995.Directors.Cut.1080p.mkv");

    [Fact]
    public async Task MovieIds_ComeFromTheServiceThatStatedThem()
    {
        var match = new MatchResult(
            MediaType.Movie,
            0.95f,
            "TMDb",
            Movie: new Movie("Heat", 1995, ProviderId: "949"),
            MovieInfo: new MovieInfo(
                "Heat", 1995, null, "tt0113277", null, null, null, null, null, null, [], [], []),
            ProviderKey: "tmdb");

        (await PreviewAsync(match, "{n} [tmdbid-{tmdbid}] [imdbid-{imdbid}] [tvdbid-{tvdbid}]"))
            .Should().Be("Heat [tmdbid-949] [imdbid-tt0113277].mkv");
    }

    [Theory]
    [InlineData("tvdb", "Show [tvdbid-42].mkv")]
    [InlineData("tvmaze", "Show [tvmazeid-42].mkv")]
    [InlineData("tmdb", "Show [tmdbid-42].mkv")]
    [InlineData("anidb", "Show.mkv")]
    public async Task SeriesId_IsNeverPresentedAsAnotherServicesId(string providerKey, string expected)
    {
        var match = new MatchResult(
            MediaType.TvSeries,
            0.95f,
            providerKey,
            Episode: new Episode("Show", 1, 1, "One", SeriesId: "42"),
            SeriesInfo: new SeriesInfo("Show", "42", null, null, null, null, null, []),
            ProviderKey: providerKey);

        (await PreviewAsync(match, "{n} [tmdbid-{tmdbid}] [tvdbid-{tvdbid}] [tvmazeid-{tvmazeid}]"))
            .Should().Be(expected);
    }

    [Fact]
    public async Task StreamTokens_UseProbedValues()
    {
        var info = new MediaInfoResult
        {
            VideoStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "hevc", ["Width"] = "1920", ["Height"] = "800",
                    ["ColorTransfer"] = "smpte2084"
                }
            ],
            AudioStreams =
            [
                new Dictionary<string, string>
                {
                    ["CodecName"] = "dts", ["Profile"] = "DTS-HD MA",
                    ["Channels"] = "6", ["ChannelLayout"] = "5.1(side)"
                }
            ]
        };

        (await PreviewAsync(Movie(), "{n} [{vf} {vc} {hdr}] [{ac} {channels}] {edition}", info))
            .Should().Be("Heat [1080p HEVC HDR10] [DTS-HD MA 5.1] Director's Cut.mkv");
    }

    [Fact]
    public async Task Hdr_ProbedSdrFile_IsLeftOut()
    {
        var info = new MediaInfoResult
        {
            VideoStreams = [new Dictionary<string, string> { ["CodecName"] = "h264", ["Height"] = "1080" }]
        };

        (await PreviewAsync(Movie(), "{n} {vc} [{hdr}]", info)).Should().Be("Heat H.264.mkv");
    }

    [Theory]
    [InlineData("vf")]
    [InlineData("vc")]
    [InlineData("ac")]
    [InlineData("channels")]
    [InlineData("hdr")]
    public async Task StreamTokens_WithoutProbe_AreReportedInsteadOfGuessed(string token)
    {
        var result = await PreviewResultAsync(Movie(), $"{{n}} {{{token}}}", null);

        result.Success.Should().BeFalse();
        result.Warnings.Should().Contain(
            $"Invalid pattern: Unknown or unavailable token(s): {token}.");
    }

    [Fact]
    public async Task TrackToken_DoesNotStartAProbe()
    {
        var mediaInfo = new Mock<IMediaInfoService>(MockBehavior.Strict);

        await CreateService(Movie(), mediaInfo.Object).PreviewAsync([Source], "{n} {track} ac");

        mediaInfo.VerifyNoOtherCalls();
    }

    private static MatchResult Movie() =>
        new(MediaType.Movie, 0.95f, "Fixture", Movie: new Movie("Heat", 1995));

    private static async Task<string> PreviewAsync(
        MatchResult match,
        string pattern,
        MediaInfoResult? info = null)
    {
        var result = await PreviewResultAsync(match, pattern, info);
        result.Success.Should().BeTrue(string.Join("; ", result.Warnings));
        return Path.GetFileName(result.NewPath)!;
    }

    private static async Task<FileOrganizationResult> PreviewResultAsync(
        MatchResult match,
        string pattern,
        MediaInfoResult? info)
    {
        var mediaInfo = new Mock<IMediaInfoService>();
        mediaInfo
            .Setup(service => service.GetMediaInfoAsync(Source, It.IsAny<CancellationToken>()))
            .ReturnsAsync(info);
        return (await CreateService(match, mediaInfo.Object).PreviewAsync([Source], pattern))
            .Should().ContainSingle().Subject;
    }

    private static RenamePreviewService CreateService(MatchResult match, IMediaInfoService mediaInfo)
    {
        var pipeline = new Mock<IMatchingPipeline>();
        pipeline
            .Setup(service => service.ProcessAsync(Source, It.IsAny<CancellationToken>()))
            .ReturnsAsync(match);
        return new RenamePreviewService(
            pipeline.Object,
            new ScribanExpressionEngine(),
            mediaInfoService: mediaInfo);
    }
}
