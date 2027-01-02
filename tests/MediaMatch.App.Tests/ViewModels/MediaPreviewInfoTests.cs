using System.Globalization;
using FluentAssertions;
using MediaMatch.App.Controls;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class MediaPreviewInfoTests : IDisposable
{
    private const string Poster = "https://static.tvmaze.com/uploads/images/original_untouched/500/1250.jpg";
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public MediaPreviewInfoTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _previousCulture;

    [Fact]
    public void FileItemFromPreview_EpisodeMatch_ShowsEveryProviderDetailInOrder()
    {
        var series = new SeriesInfo(
            "The Pitt", "54723", "A day in a Pittsburgh emergency room.", "HBO Max", "Running",
            8.2, 50, ["Drama", " Medical "], PosterUrl: Poster);
        var episode = new Episode("The Pitt", 1, 7, "All Good Things...", AirDate: new SimpleDate(2025, 2, 20), SeriesId: "54723");
        var identity = MatchIdentity.From(new MatchResult(MediaType.TvSeries, 0.95f, "tvmaze", episode, SeriesInfo: series));
        var preview = new FileOrganizationResult(
            @"C:\in\the.pitt.s01e07.mkv", @"C:\out\The Pitt - S01E07.mkv", 0.95f, MediaType.TvSeries, [], true, identity);

        var card = new PairedReviewItemViewModel(null, FileItemViewModel.FromPreview(preview)).PreviewInfo;

        card.Should().NotBeNull();
        card!.Title.Should().Be("The Pitt");
        card.Subtitle.Should().Be("S01E07 · All Good Things...");
        card.HasPoster.Should().BeTrue();
        card.Overview.Should().Be("A day in a Pittsburgh emergency room.");
        card.Details.Select(detail => detail.Text).Should().Equal(
            "Source: TVmaze #54723",
            "Match confidence: 95%",
            "Aired: 2/20/2025",
            "Network: HBO Max",
            "Genres: Drama, Medical",
            "Rating: 8.2/10",
            "Status: Running");
    }

    [Fact]
    public void FromIdentity_MovieWithFewFields_HidesMissingFieldsAndUsesMovieLabels()
    {
        var identity = new MatchIdentity(
            MediaType.Movie, "Heat", 1995, null, null, null, "TMDb", null,
            Network: "  ", AirDate: new SimpleDate(1995, 12, 15));

        var card = MediaPreviewInfo.FromIdentity(identity, posterUrl: "", confidence: 0)!;

        card.Subtitle.Should().Be("1995");
        card.HasPoster.Should().BeFalse();
        card.HasOverview.Should().BeFalse();
        card.Details.Select(detail => detail.Text).Should().Equal("Source: TMDb", "Released: 12/15/1995");
        card.AutomationName.Should().Be(
            "Match details: Heat. 1995. Source: TMDb. Released: 12/15/1995. No poster available");
    }

    [Fact]
    public void FromIdentity_MovieStudio_IsLabelledStudio()
    {
        var identity = new MatchIdentity(
            MediaType.Movie, "Heat", 1995, null, null, null, "TMDb", "949", Network: "Warner Bros.");

        MediaPreviewInfo.FromIdentity(identity)!.Details.Select(detail => detail.Text)
            .Should().Equal("Source: TMDb #949", "Studio: Warner Bros.");
    }

    [Theory]
    [InlineData(1.5, 11.0)]
    [InlineData(-0.1, 0.0)]
    public void Details_OutOfRangeConfidenceAndRating_AreHidden(double confidence, double rating)
    {
        var card = new MediaPreviewInfo(MediaType.TvSeries, "Show", Confidence: confidence, Rating: rating);

        card.Details.Should().BeEmpty();
    }

    [Fact]
    public void FromIdentity_FieldsTheMatchLacks_AreTakenFromTheSameCandidate()
    {
        var identity = new MatchIdentity(MediaType.TvSeries, "Show", 2020, 2, 3, null, "tvmaze", "9");
        var candidate = identity with
        {
            Network = "BBC One",
            Synopsis = "A detective show.",
            PosterUrl = Poster,
            Status = "Ended",
            Genres = ["Crime"],
            Rating = 7.5
        };

        var card = MediaPreviewInfo.FromIdentity(identity, details: candidate)!;

        card.Subtitle.Should().Be("S02E03");
        card.PosterUrl.Should().Be(Poster);
        card.Overview.Should().Be("A detective show.");
        card.Details.Select(detail => detail.Text).Should().Equal(
            "Source: TVmaze #9", "Network: BBC One", "Genres: Crime", "Rating: 7.5/10", "Status: Ended");
    }

    [Fact]
    public void FromIdentity_NoMatch_ReturnsNoCard()
    {
        MediaPreviewInfo.FromIdentity(null).Should().BeNull();
        MediaPreviewInfo.FromIdentity(new MatchIdentity(MediaType.Movie, " ", null, null, null, null, "TMDb", "1"))
            .Should().BeNull();
        FileItemViewModel.FromPreview(FileOrganizationResult.Failed(@"C:\in\a.mkv", "No match")).PreviewInfo
            .Should().BeNull();
    }

    [Fact]
    public void AutomationName_EpisodeWithPoster_DescribesTheWholeCard()
    {
        var card = new MediaPreviewInfo(
            MediaType.TvSeries, "The Pitt", "S01E07 · All Good Things", Poster, "TVmaze", "54723", 0.95,
            Overview: "A day in the ER.");

        card.AutomationName.Should().Be(
            "Match details: The Pitt. S01E07 · All Good Things. Source: TVmaze #54723. Match confidence: 95%. A day in the ER.");
    }

    [Fact]
    public void Place_RoomBelowTheRow_PutsTheCardUnderTheRowAlignedWithThePoster()
    {
        var poster = new MediaPreviewBounds(500, 100, 32, 46);
        var row = new MediaPreviewBounds(20, 96, 900, 60);

        MediaPreviewPlacement.Place(poster, row, 360, 240, 1200, 800)
            .Should().Be(new MediaPreviewPosition(500, 160));
    }

    [Fact]
    public void Place_RowNearTheBottom_PutsTheCardAboveTheRow()
    {
        var poster = new MediaPreviewBounds(500, 600, 32, 46);
        var row = new MediaPreviewBounds(20, 596, 900, 60);

        MediaPreviewPlacement.Place(poster, row, 360, 240, 1200, 800)
            .Should().Be(new MediaPreviewPosition(500, 352));
    }

    [Fact]
    public void Place_NoRoomAboveOrBelow_PutsTheCardBesideThePosterInsideTheWindow()
    {
        var poster = new MediaPreviewBounds(900, 120, 32, 46);
        var row = new MediaPreviewBounds(20, 100, 1100, 200);

        MediaPreviewPlacement.Place(poster, row, 360, 240, 1200, 400)
            .Should().Be(new MediaPreviewPosition(536, 120), "the right side has no room, so the card goes left");
        MediaPreviewPlacement.Place(poster with { X = 100 }, row, 360, 240, 1200, 400)
            .Should().Be(new MediaPreviewPosition(136, 120));
    }

    [Fact]
    public void Place_NarrowWindow_KeepsTheCardInsideTheWindow()
    {
        var poster = new MediaPreviewBounds(300, 100, 32, 46);
        var row = new MediaPreviewBounds(0, 96, 400, 60);

        var position = MediaPreviewPlacement.Place(poster, row, 360, 240, 400, 800);

        position.Should().Be(new MediaPreviewPosition(32, 160));
        (position.X + 360).Should().BeLessThanOrEqualTo(400 - MediaPreviewPlacement.WindowMargin);
    }
}
