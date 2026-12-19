using FluentAssertions;
using MediaMatch.Application.Services;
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
    public void SourceOnlyRowCommands_TargetTheInvokingSourceBeforeMatch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_source_row_actions_").FullName;
        try
        {
            var firstPath = Path.Combine(root, "first.mkv");
            var secondPath = Path.Combine(root, "second.mkv");
            File.WriteAllText(firstPath, "first");
            File.WriteAllText(secondPath, "second");
            var vm = new HomeViewModel();
            vm.AddFiles([firstPath, secondPath]);
            var first = vm.PairedReviewRows.Single(pair => pair.Key == firstPath);
            var second = vm.PairedReviewRows.Single(pair => pair.Key == secondPath);

            first.Review.Should().BeNull();
            vm.MoveReviewRowDownCommand.CanExecute(first.Source).Should().BeTrue();
            vm.RevealReviewRowCommand.CanExecute(first.Source).Should().BeTrue();
            vm.RemoveReviewRowCommand.CanExecute(second.Source).Should().BeTrue();

            vm.MoveReviewRowDownCommand.Execute(first.Source);
            vm.OriginalFiles.Select(row => row.FilePath)
                .Should().Equal(secondPath, firstPath);
            vm.RemoveReviewRowCommand.Execute(second.Source);
            vm.OriginalFiles.Select(row => row.FilePath).Should().Equal(firstPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
    public void SourceOnlyPair_DisablesReviewActionsWithoutAResolvedIdentity()
    {
        var source = Source(@"C:\Incoming\movie.mkv");
        var unresolved = Review(
            source.FilePath,
            "Unresolved.mkv",
            Guid.Empty);
        unresolved.MatchIdentity = string.Empty;
        var sourceOnly = new PairedReviewItemViewModel(source, null);
        var reviewPair = new PairedReviewItemViewModel(source, unresolved);

        sourceOnly.CanEditMatch.Should().BeFalse();
        sourceOnly.CanEditDestination.Should().BeFalse();
        sourceOnly.CanRematch.Should().BeFalse();
        sourceOnly.CanEditFormat.Should().BeTrue();
        sourceOnly.CanMoveUp.Should().BeFalse();
        sourceOnly.CanReveal.Should().BeTrue();
        sourceOnly.CanRemove.Should().BeTrue();
        reviewPair.CanEditDestination.Should().BeFalse();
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
