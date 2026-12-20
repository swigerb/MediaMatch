using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class PairedReviewTests
{
    [Fact]
    public async Task MatchCommand_DiscoveredSubtitleIsRebuilt_RestoresItsReviewCheckboxNotTheVideoOrSource()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_pair_focus_").FullName;
        try
        {
            var video = await CreateFileAsync(root, "Show.S01E01.mkv");
            var subtitle = await CreateFileAsync(root, "Show.S01E01.en.srt");
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), root,
                    RenameAction.Move, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileOrganizationPlan(Guid.NewGuid(), root, RenameAction.Move, [Result(video, 1)]));
            var vm = CreateViewModel(root, preview.Object);
            vm.AddFiles([video]);
            await vm.MatchCommand.ExecuteAsync(null);

            var videoRow = vm.PairedReviewRows.Single(pair => pair.Key == video);
            var original = vm.PairedReviewRows.Single(pair => pair.Key == subtitle);
            original.Source.Should().BeNull();
            original.IsReviewMatched.Should().BeTrue();
            var origin = new ReviewShortcutOrigin(original, "PairedMatchSelectionCheckBox");
            origin.TryFollowRemoval(vm.PairedReviewRows, videoRow).Should().BeFalse();

            var displaced = false;
            vm.PairedReviewRows.CollectionChanged += (_, change) =>
            {
                if (change.OldItems?.Contains(original) == true)
                    displaced = origin.TryFollowRemoval(vm.PairedReviewRows, videoRow);
            };
            await vm.MatchCommand.ExecuteAsync(null);

            displaced.Should().BeTrue("WinUI transfers focus to the surviving video item on removal");
            var replacement = vm.PairedReviewRows.Single(pair => pair.Key == subtitle);
            replacement.Should().NotBeSameAs(original);
            replacement.IsReviewMatched.Should().BeTrue();
            origin.ResolveRow(vm.PairedReviewRows).Should().BeSameAs(replacement);
            new[] { "PairedSourceSelectionCheckBox", "PairedMatchSelectionCheckBox", "ChooseMatchButton" }
                .Where(origin.MatchesControl).Should().Equal("PairedMatchSelectionCheckBox");
            origin.TryFollowRemoval(vm.PairedReviewRows, replacement).Should().BeFalse(
                "a subsequent move off the still-present video is deliberate");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReviewShortcutOrigin_MissingCompanion_DoesNotFollowReusedIndexOrDuplicateName()
    {
        var firstPath = Path.GetFullPath(Path.Combine("First", "movie.srt"));
        var secondPath = Path.GetFullPath(Path.Combine("Second", "movie.srt"));
        var first = new PairedReviewItemViewModel(null, Review(firstPath, "Movie.srt", Guid.Empty));
        var second = new PairedReviewItemViewModel(null, Review(secondPath, "Movie.srt", Guid.Empty));
        var replacement = new PairedReviewItemViewModel(null, Review(first.Key, "New name.srt", Guid.Empty));
        var origin = new ReviewShortcutOrigin(first, "PairedMatchSelectionCheckBox");

        first.Update(null, null);

        origin.ResolveRow([second]).Should().BeNull();
        origin.ResolveRow([second, replacement]).Should().BeSameAs(replacement);
    }

    [Fact]
    public async Task MatchCommand_CleanBoundaryPreselected_UncertainAndPartialCountsStayAccurate()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_pair_selection_").FullName;
        try
        {
            var clean = await CreateFileAsync(root, "Show.S01E01.mkv");
            var uncertain = await CreateFileAsync(root, "Show.S01E02.mkv");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [
                    Result(clean, 0.85),
                    Result(uncertain, 0.8499)
                ]);
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    root,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            var vm = CreateViewModel(root, preview.Object);
            vm.AddFiles([clean, uncertain]);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Single(row => row.FilePath == clean).IsSelected.Should().BeTrue();
            vm.MatchedFiles.Single(row => row.FilePath == uncertain).IsSelected.Should().BeFalse();
            vm.SelectedReviewedFileCount.Should().Be(1);
            vm.AreAllReviewedFilesSelected.Should().BeNull();
            vm.FileCountDisplay.Should().Contain("1/2 selected for Apply");

            vm.SetReviewedFilesSelected(false);
            vm.SelectedReviewedFileCount.Should().Be(0);
            vm.FileCountDisplay.Should().Contain("0/2 selected for Apply");

            vm.MatchedFiles[1].IsSelected = true;
            vm.SelectedReviewedFileCount.Should().Be(1);
            vm.FileCountDisplay.Should().Contain("1/2 selected for Apply");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PairedReviewRows_ReconcileMismatchedReviewOrderBySourcePath()
    {
        var first = Source(@"C:\Incoming\first.mkv");
        var second = Source(@"C:\Incoming\second.mkv");
        var vm = new HomeViewModel();
        vm.OriginalFiles.Add(first);
        vm.OriginalFiles.Add(second);
        vm.MatchedFiles.Add(Review(second.FilePath, "Second.mkv", Guid.Empty));
        vm.MatchedFiles.Add(Review(first.FilePath, "First.mkv", Guid.Empty));

        var pairs = vm.PairedReviewRows;
        pairs.Select(pair => pair.Source!.FilePath)
            .Should().Equal(first.FilePath, second.FilePath);
        pairs.Should().OnlyContain(pair =>
            pair.Source!.FilePath == pair.Review!.FilePath);
    }

    [Fact]
    public void CompanionSelection_ChangesWholeUnitAndAggregateCounts()
    {
        var unitId = Guid.NewGuid();
        var vm = new HomeViewModel();
        vm.OriginalFiles.Add(Source(@"C:\Incoming\movie.mkv"));
        vm.OriginalFiles.Add(Source(@"C:\Incoming\movie.en.srt"));
        vm.MatchedFiles.Add(Review(@"C:\Incoming\movie.mkv", "Movie.mkv", unitId));
        vm.MatchedFiles.Add(Review(@"C:\Incoming\movie.en.srt", "Movie.en.srt", unitId));

        vm.MatchedFiles[0].IsSelected = true;

        vm.MatchedFiles.Should().OnlyContain(row => row.IsSelected);
        vm.SelectedReviewedFileCount.Should().Be(2);
        vm.AreAllReviewedFilesSelected.Should().BeTrue();

        vm.MatchedFiles[1].IsSelected = false;
        vm.MatchedFiles.Should().OnlyContain(row => !row.IsSelected);
        vm.SelectedReviewedFileCount.Should().Be(0);
    }

    [Fact]
    public void PairedActions_AreMutuallyExclusiveForMatchesConflictsAndSkippedRows()
    {
        var source = Source(@"C:\Incoming\movie.mkv");
        var review = Review(source.FilePath, "Movie.mkv", Guid.Empty);
        review.CanMatchByProviderId = true;

        new PairedReviewItemViewModel(source, review).ShowMatchActions.Should().BeTrue();

        review.ReviewState = MatchReviewState.Conflict;
        review.IsMatched = false;
        new PairedReviewItemViewModel(source, review).ShowMatchActions.Should().BeFalse();

        review.ReviewState = MatchReviewState.Skipped;
        new PairedReviewItemViewModel(source, review).ShowMatchActions.Should().BeFalse();
    }

    [Fact]
    public void PairedReviewRows_AlreadyOrganized_SourceDisplayMatchesReviewState()
    {
        var source = Source(@"C:\Incoming\movie.mkv");
        var review = Review(source.FilePath, "movie.mkv", Guid.Empty);
        review.MarkAlreadyOrganized(FileOrganizationNoOp.Message);
        source.ApplySourceMatch(review);

        var pair = new PairedReviewItemViewModel(source, review);

        pair.SourceStatusDisplay.Should().Be("Already organized");
        pair.SourceAutomationName.Should().Be(
            "movie.mkv, TV Series, already organized");
    }

    private static HomeViewModel CreateViewModel(
        string root,
        IRenamePreviewService preview)
    {
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
        {
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = root,
                SeriesRoot = root
            }
        });
        return new HomeViewModel(
            null,
            null,
            null,
            NullLogger<HomeViewModel>.Instance,
            settings.Object,
            preview);
    }

    private static FileOrganizationResult Result(string path, double confidence) =>
        new(
            path,
            Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".reviewed.mkv"),
            (float)confidence,
            MediaType.TvSeries,
            [],
            true,
            new MatchIdentity(
                MediaType.TvSeries,
                "Show",
                null,
                1,
                1,
                "Episode",
                "fixture",
                Guid.NewGuid().ToString("N")));

    private static FileItemViewModel Source(string path) => new()
    {
        FilePath = path,
        OriginalFileName = Path.GetFileName(path),
        OriginalFolder = Path.GetDirectoryName(path) ?? string.Empty,
        MediaType = nameof(MediaType.TvSeries)
    };

    private static FileItemViewModel Review(string path, string name, Guid unitId) =>
        FileItemViewModel.FromPreview(new FileOrganizationResult(
            path,
            Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, name),
            1,
            MediaType.TvSeries,
            [],
            true,
            new MatchIdentity(
                MediaType.TvSeries,
                "Show",
                2026,
                1,
                1,
                "Episode",
                "fixture",
                "42"),
            UnitId: unitId));

    private static async Task<string> CreateFileAsync(string root, string name)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllTextAsync(path, name);
        return path;
    }
}
