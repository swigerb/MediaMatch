using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class EpisodeAlignmentTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_alignment_").FullName;
    private readonly List<string> _previewed = [];
    private Exception? _previewFailure;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Handoff_MoreEpisodesThanFiles_ShowsEpisodesWithoutFile()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv"], 1, 2, 3);

        Describe(vm).Should().Equal(
            "Show.S01E01.mkv|S01E01 · Part 1", "Show.S01E02.mkv|S01E02 · Part 2", "|S01E03 · Part 3");
        var extra = vm.PairedReviewRows[2];
        extra.IsEpisodeWithoutFile.Should().BeTrue();
        extra.CanChangeInclusion.Should().BeFalse();
        extra.DisplayDestinationFileName.Should().Be("S01E03 · Part 3");
        vm.MatchedFiles.Should().HaveCount(2, "an episode without a file is never part of the plan");
        vm.MatchedCount.Should().Be(2);
    }

    [Fact]
    public async Task MoveEpisode_SwapsTargetsAndKeepsFileOrder()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv", "Show.S01E03.mkv"], 1, 2, 3);
        _previewed.Clear();

        var key = await MoveAsync(vm, 0, 1, AlignmentSide.Episode);

        Describe(vm).Should().Equal(
            "Show.S01E01.mkv|S01E02 · Part 2", "Show.S01E02.mkv|S01E01 · Part 1", "Show.S01E03.mkv|S01E03 · Part 3");
        Destinations(vm).Should().Equal("Part 2.mkv", "Part 1.mkv", "Part 3.mkv");
        key.Should().Be(vm.PairedReviewRows[1].Key, "focus follows the moved episode");
        _previewed.Should().Equal("Show.S01E01.mkv", "Show.S01E02.mkv");
    }

    [Fact]
    public async Task MoveSource_KeepsEpisodeOrderAndRowIdentity()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv", "Show.S01E03.mkv"], 1, 2, 3);
        var moved = vm.PairedReviewRows[2];

        var key = await MoveAsync(vm, 2, 0, AlignmentSide.Source);

        Describe(vm).Should().Equal(
            "Show.S01E03.mkv|S01E01 · Part 1", "Show.S01E01.mkv|S01E02 · Part 2", "Show.S01E02.mkv|S01E03 · Part 3");
        vm.PairedReviewRows[0].Should().BeSameAs(moved);
        key.Should().Be(moved.Key);
        vm.OriginalFiles.Select(row => row.OriginalFileName).Should().Equal(
            "Show.S01E03.mkv", "Show.S01E01.mkv", "Show.S01E02.mkv");
        Destinations(vm).Should().Equal("Part 1.mkv", "Part 2.mkv", "Part 3.mkv");
    }

    [Fact]
    public async Task MoveSource_ToEpisodeWithoutFile_LeavesTheOldEpisodeWithoutFile()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv"], 1, 2);

        await MoveAsync(vm, 0, 1, AlignmentSide.Source);

        Describe(vm).Should().Equal("|S01E01 · Part 1", "Show.S01E01.mkv|S01E02 · Part 2");
        Destinations(vm).Should().Equal("Part 2.mkv");
    }

    [Fact]
    public async Task MoveEpisode_ToFileWithoutEpisode_AddsThatFileToThePlan()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "bonus.mkv"], 1);
        Describe(vm).Should().Equal("Show.S01E01.mkv|S01E01 · Part 1", "bonus.mkv|");

        await MoveAsync(vm, 0, 1, AlignmentSide.Episode);

        Describe(vm).Should().Equal("Show.S01E01.mkv|", "bonus.mkv|S01E01 · Part 1");
        vm.MatchedFiles.Select(row => (row.OriginalFileName, row.NewFileName)).Should().Equal(("bonus.mkv", "Part 1.mkv"));

        await MoveAsync(vm, 1, 0, AlignmentSide.Episode);
        vm.MatchedFiles.Select(row => (row.OriginalFileName, row.NewFileName))
            .Should().Equal(("Show.S01E01.mkv", "Part 1.mkv"));
    }

    [Fact]
    public async Task Move_ClearsOnlyTheChangedRowsApproval()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv", "Show.S01E03.mkv"], 1, 2, 3);
        vm.MatchedFiles.Should().OnlyContain(row => row.IsSelected);

        await MoveAsync(vm, 0, 1, AlignmentSide.Episode);

        vm.MatchedFiles.Select(row => row.IsSelected).Should().Equal(false, false, true);
        vm.CanApplyRenames.Should().BeTrue("the unchanged row is still approved");
        vm.SelectedReviewedFileCount.Should().Be(1);
    }

    [Fact]
    public async Task Move_AtTheEndsOrOnTheEmptySide_IsUnavailable()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "bonus.mkv"], 1, 2);
        var rows = vm.PairedReviewRows;
        rows.Should().HaveCount(3);

        vm.GetAlignedNeighbour(rows[0], -1).Should().BeNull();
        vm.GetAlignedNeighbour(rows[2], 1).Should().BeNull();
        vm.GetAlignedNeighbour(rows[0], 1).Should().BeSameAs(rows[1]);
        vm.CanMoveAligned(rows[2], rows[1], AlignmentSide.Source).Should().BeFalse("the row has no file");
        vm.CanMoveAligned(rows[1], rows[0], AlignmentSide.Episode).Should().BeFalse("the row has no episode");
        vm.CanMoveAligned(rows[0], rows[0], AlignmentSide.Source).Should().BeFalse();
        (await vm.MoveAlignedAsync(rows[2], rows[1], AlignmentSide.Source)).Should().BeNull();
    }

    [Fact]
    public async Task Move_DuplicateLabels_MovesTheChosenEpisodeAndClearsTheConflict()
    {
        var vm = await CreateAsync(["Show.S01E01.720p.mkv", "Show.S01E01.1080p.mkv"], 1, 2);
        Describe(vm).Should().Equal(
            "Show.S01E01.720p.mkv|S01E01 · Part 1", "Show.S01E01.1080p.mkv|S01E01 · Part 1", "|S01E02 · Part 2");
        vm.MatchedFiles.Should().OnlyContain(row => row.IsConflict);
        var second = vm.PairedReviewRows[1].Episode;

        await MoveAsync(vm, 1, 2, AlignmentSide.Episode);

        vm.PairedReviewRows[2].Episode.Should().BeSameAs(second);
        vm.MatchedFiles.Should().OnlyContain(row => !row.IsConflict && row.IsMatched);
        Destinations(vm).Should().Equal("Part 1.mkv", "Part 2.mkv");
    }

    [Fact]
    public async Task Move_PreviewFails_KeepsTheReviewedPairs()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv"], 1, 2);
        var before = Describe(vm);
        _previewFailure = new InvalidOperationException("The provider is offline.");

        (await MoveAsync(vm, 0, 1, AlignmentSide.Source)).Should().BeNull();

        Describe(vm).Should().Equal(before);
        vm.StatusMessage.Should().Contain("The provider is offline.");
        vm.MatchedFiles.Should().OnlyContain(row => row.IsSelected);
        vm.CanApplyRenames.Should().BeTrue();
    }

    [Fact]
    public async Task Move_ThenApply_RenamesFilesToTheirNewEpisodes()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv"], 1, 2);
        await MoveAsync(vm, 0, 1, AlignmentSide.Source);
        foreach (var row in vm.MatchedFiles)
            row.IsSelected = true;

        await vm.RenameCommand.ExecuteAsync(null);

        File.ReadAllText(Path.Combine(_root, "Part 1.mkv")).Should().Be("Show.S01E02.mkv");
        File.ReadAllText(Path.Combine(_root, "Part 2.mkv")).Should().Be("Show.S01E01.mkv");
    }

    [Fact]
    public async Task Rematch_KeepsTheAssignedEpisode()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv"], 1, 2);
        await MoveAsync(vm, 0, 1, AlignmentSide.Episode);

        await vm.RematchRowCommand.ExecuteAsync(vm.PairedReviewRows[0].Review);

        Destinations(vm).Should().Equal("Part 2.mkv", "Part 1.mkv");
    }

    [Fact]
    public async Task RemoveEpisodeWithoutFile_KeepsTheReview_AndNewInputEndsTheAlignment()
    {
        var vm = await CreateAsync(["Show.S01E01.mkv"], 1, 2);

        vm.RemoveSelectedCommand.Execute(vm.PairedReviewRows[1].Key);
        Describe(vm).Should().Equal("Show.S01E01.mkv|S01E01 · Part 1");
        vm.CanApplyRenames.Should().BeTrue();

        vm.AddFiles([Create("Show.S01E02.mkv")]);
        vm.IsAligned.Should().BeFalse();
        vm.PairedReviewRows.Should().OnlyContain(row => !row.CanMoveSource && !row.CanMoveEpisode);
    }

    [Fact]
    public async Task MoveEpisode_CompanionsFollowTheirVideo()
    {
        Create("Show.S01E01.en.srt");
        var vm = await CreateAsync(["Show.S01E01.mkv", "Show.S01E02.mkv"], 1, 2);

        await MoveAsync(vm, 0, 1, AlignmentSide.Episode);

        vm.MatchedFiles.Select(row => (row.OriginalFileName, row.NewFileName)).Should().BeEquivalentTo(
        [
            ("Show.S01E01.mkv", "Part 2.mkv"),
            ("Show.S01E01.en.srt", "Part 2.en.srt"),
            ("Show.S01E02.mkv", "Part 1.mkv")
        ]);
    }

    private static List<string> Describe(HomeViewModel vm) => vm.PairedReviewRows
        .Where(row => row.CanMoveSource || row.CanMoveEpisode)
        .Select(row => $"{row.Source?.OriginalFileName}|{row.Episode?.Label}")
        .ToList();

    private static IEnumerable<string> Destinations(HomeViewModel vm) => vm.MatchedFiles.Select(row => row.NewFileName);

    private static Task<string?> MoveAsync(HomeViewModel vm, int from, int to, AlignmentSide side) =>
        vm.MoveAlignedAsync(vm.PairedReviewRows[from], vm.PairedReviewRows[to], side);

    private string Create(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, name);
        return path;
    }

    private async Task<HomeViewModel> CreateAsync(string[] names, params int[] numbers)
    {
        var episodes = numbers.Select(number => new Episode("Show", 1, number, $"Part {number}")).ToList();
        var preview = new Mock<IRenamePreviewService>();
        preview.As<IOptionsRenamePreviewService>()
            .Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<RenameAction>(), It.IsAny<MatchingOptions>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<string> files, string _, string root, RenameAction action,
                MatchingOptions options, CancellationToken _) => _previewFailure is { } failure
                    ? Task.FromException<FileOrganizationPlan>(failure)
                    : Task.FromResult(new FileOrganizationPlan(
                        Guid.NewGuid(), root, action, files.Select(file => Preview(file, options)).ToList())));
        var paths = names.Select(Create).ToArray();
        var batch = new BatchOperationService(
            new FileOrganizationService(preview.Object, new PhysicalFileSystem()));
        var vm = new HomeViewModel(batch, null, null, null, previewService: preview.Object);
        vm.AddFiles(paths);
        await vm.PreviewEpisodesHandoffAsync(new EpisodesRenameHandoffEventArgs(
            paths, "TVMaze", new SearchResult("Show", 7),
            new SeriesInfo("Show", "7", null, null, null, null, null, []), episodes));
        await vm.WaitForConflictComparisonsAsync();
        return vm;
    }

    private FileOrganizationResult Preview(string file, MatchingOptions options)
    {
        _previewed.Add(Path.GetFileName(file));
        var context = options.EpisodeSeriesContext!;
        var episode = context.AssignedEpisode ?? context.Episodes.First(entry =>
            Path.GetFileName(file).Contains($"E{entry.EpisodeNumber:00}", StringComparison.Ordinal));
        return new FileOrganizationResult(
            file, Path.Combine(_root, episode.Title + ".mkv"), 1, MediaType.TvSeries, [], true,
            new MatchIdentity(
                MediaType.TvSeries, "Show", null, episode.Season, episode.EpisodeNumber, episode.Title, "TVMaze", "7"));
    }
}
