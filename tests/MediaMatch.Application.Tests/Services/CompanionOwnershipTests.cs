using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Tests.Services;

public sealed class CompanionOwnershipTests : IDisposable
{
    private readonly string _root =
        Directory.CreateTempSubdirectory("mediamatch_companion_owner_").FullName;

    [Theory]
    [InlineData("Movie.srt", true)]
    [InlineData("Movie.en.srt", true)]
    [InlineData("Movie.en.forced.ass", true)]
    [InlineData("Movie.eng.SDH.srt", true)]
    [InlineData("Movie.pt-BR.srt", true)]
    [InlineData("Movie.zh-Hans.sub", true)]
    [InlineData("Movie.English.2.idx", true)]
    [InlineData("Movie.forced.vtt", true)]
    [InlineData("Movie.nfo", true)]
    [InlineData("Movie-poster.jpg", true)]
    [InlineData("Movie-fanart2.png", true)]
    [InlineData("Movie.Returns.srt", false)]
    [InlineData("Movie.2.srt", false)]
    [InlineData("Movie.Returns.en.srt", false)]
    [InlineData("Movie-Returns.nfo", false)]
    [InlineData("Movie-Returns-poster.jpg", false)]
    [InlineData("Movies.srt", false)]
    [InlineData("Movie 2.en.srt", false)]
    public void Find_AdjacentFile_AcceptsOnlyKnownQualifiers(string companion, bool owned)
    {
        var video = Create("Movie.mkv");
        var path = Create(companion);

        CompanionFileMatcher.Find(video, includeSubtitles: true, includeSidecars: true)
            .Contains(path).Should().Be(owned);
        CompanionFileMatcher.FindOwningPrimary(path, [video]).Should().Be(owned ? video : null);
    }

    [Fact]
    public void Expand_TwoVideosWithTheSameName_LeavesTheirSharedSubtitleAlone()
    {
        var mkv = Create("Movie.mkv");
        Create("Movie.mp4");
        Create("Movie.en.srt");

        var items = CompanionPlanBuilder.Expand([Result(mkv)], includeSubtitles: true, includeSidecars: true);

        items.Should().ContainSingle().Which.OriginalPath.Should().Be(mkv);
    }

    [Fact]
    public void Expand_CompanionsOff_KeepsOnlyExplicitCompanionsWithTheirVideo()
    {
        var video = Create("Movie.mkv");
        var explicitSubtitle = Create("Movie.en.srt");
        Create("Movie.nfo");

        var items = CompanionPlanBuilder.Expand(
            [Result(video), Result(explicitSubtitle), Result(video)],
            includeSubtitles: false,
            includeSidecars: false);

        items.Select(item => item.OriginalPath).Should().Equal(video, explicitSubtitle);
        items[1].NewPath.Should().Be(Path.Combine(_root, "out", "Renamed.en.srt"));
        items[1].UnitId.Should().Be(items[0].UnitId).And.NotBe(Guid.Empty);
    }

    [Fact]
    public void ReplaceReviewedUnit_CompanionsOff_KeepsTheExplicitSubtitle()
    {
        var video = Create("Movie.mkv");
        var subtitle = Create("Movie.en.srt");
        Create("Movie.nfo");
        var plan = CompanionPlanBuilder.Expand(
            new FileOrganizationPlan(Guid.NewGuid(), _root, RenameAction.Move, [Result(video), Result(subtitle)]),
            includeSubtitles: false,
            includeSidecars: false);
        var edited = plan.Items[0] with { NewPath = Path.Combine(_root, "out", "Edited.mkv") };

        var (updated, _) = CompanionPlanBuilder.ReplaceReviewedUnit(
            plan, plan.Items[0], edited, includeAdjacent: false);

        updated.Items.Select(item => Path.GetFileName(item.NewPath)).Should().Equal("Edited.mkv", "Edited.en.srt");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Create(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, name);
        return path;
    }

    private FileOrganizationResult Result(string source) =>
        new(source, Path.Combine(_root, "out", "Renamed" + Path.GetExtension(source)), 1f, MediaType.Movie, [], Success: true);
}
