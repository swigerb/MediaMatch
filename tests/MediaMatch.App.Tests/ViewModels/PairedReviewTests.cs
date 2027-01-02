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
    [Theory]
    [InlineData("Pending", ProviderStatusTone.Neutral)]
    [InlineData("Ready", ProviderStatusTone.Attention)]
    [InlineData("Needs review", ProviderStatusTone.Caution)]
    [InlineData("Conflict", ProviderStatusTone.Critical)]
    [InlineData("Copied", ProviderStatusTone.Success)]
    public void ReviewCard_EachState_HasItsOwnToneIconAndLabel(string label, ProviderStatusTone tone)
    {
        var (_, review) = CreateCard(label);
        var pair = new PairedReviewItemViewModel(null, review);

        pair.ReviewStatusLabel.Should().Be(label);
        pair.ReviewTone.Should().Be(tone);
        new[] { "Pending", "Ready", "Needs review", "Conflict", "Copied" }
            .Select(state => new PairedReviewItemViewModel(null, CreateCard(state).Review).ReviewStateGlyph)
            .Should().OnlyHaveUniqueItems("color alone must not tell the states apart");
        pair.HasOperation.Should().Be(label is "Ready" or "Conflict");
    }

    [Theory]
    [InlineData("Ready")]
    [InlineData("Conflict")]
    public void CompanionWithoutSourceRow_ShowsItsReviewStateOnBothSides(string expected)
    {
        var pair = new PairedReviewItemViewModel(null, CreateCard(expected).Review);

        pair.Review!.ReviewStatusLabel.Should().Be(expected);
        pair.SourceStatusDisplay.Should().Be(expected);
        pair.SourceMetadataDisplay.Should().EndWith($" · {expected}");
    }

    [Fact]
    public void ReviewCard_Conflict_ShortensPathsAndKeepsTheFullReason()
    {
        var (destination, review) = CreateCard("Conflict");
        var pair = new PairedReviewItemViewModel(null, review);

        pair.CompactPreviewWarning.Should().Be("Destination already exists: Movie.mkv");
        pair.PreviewWarning.Should().Be($"Destination already exists: {destination}");
        pair.ReviewAutomationName.Should().Contain(destination);
        pair.HasIncomingFileSummary.Should().BeTrue("the summary is still loading");
        review.TryCompleteConflictComparison(review.ConflictComparisonKey!, true, string.Empty, "4 B").Should().BeTrue();
        pair.HasIncomingFileSummary.Should().BeFalse("an unknown size needs no placeholder");
        pair.HasExistingFileSummary.Should().BeTrue();
    }

    [Fact]
    public void ReviewCard_ArtworkAndType_ComeFromTheMatch()
    {
        var (_, review) = CreateCard("Ready", "https://example.test/poster.jpg");
        var source = new FileItemViewModel { FilePath = review.FilePath, OriginalFileName = "in.mkv", MediaType = "Video" };

        var pending = new PairedReviewItemViewModel(source, null);
        pending.ArtworkUrl.Should().BeEmpty();
        pending.SourceMetadataDisplay.Should().StartWith("Video · ");
        var matched = new PairedReviewItemViewModel(source, review);
        matched.ArtworkUrl.Should().Be("https://example.test/poster.jpg");
        matched.SourceMetadataDisplay.Should().StartWith("Movie · ");
        matched.MediaTypeGlyph.Should().NotBe(pending.MediaTypeGlyph);
        new PairedReviewItemViewModel(source, CreateCard("Ready").Review).ArtworkUrl.Should().BeEmpty();
    }

    private static (string Destination, FileItemViewModel Review) CreateCard(string state, string? poster = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "mediamatch_card");
        var destination = Path.Combine(folder, "output", "Movie.mkv");
        var matched = state is not ("Pending" or "Needs review");
        var review = FileItemViewModel.FromPreview(
            new FileOrganizationResult(
                Path.Combine(folder, "in.mkv"),
                matched ? destination : null,
                matched ? 1 : 0,
                MediaType.Movie,
                state == "Conflict" ? [$"Destination already exists: {destination}"] : [],
                state is "Ready" or "Copied",
                matched
                    ? new MatchIdentity(MediaType.Movie, "Movie", 2026, null, null, null, "fixture", "1",
                        ProviderKey: "fixture", PosterUrl: poster)
                    : null),
            action: RenameAction.Copy);
        if (state == "Pending")
            review.ReviewState = MatchReviewState.Pending;
        if (state == "Copied")
            review.MarkCompleted(destination, RenameAction.Copy, moveSource: false);
        return (destination, review);
    }

    [Fact]
    public void ReviewLayout_ResizingAndReconcilingPairs_UsesOneLiveLayoutWithoutReplacingRows()
    {
        var vm = new HomeViewModel();
        var source = Source(Path.GetFullPath("Breaking.Bad.S01E01.mkv"));
        vm.OriginalFiles.Add(source);
        var original = vm.PairedReviewRows.Single();
        var changes = new List<string?>();
        original.ReviewLayout.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        vm.ReviewLayout.UpdateWidth(1000);
        original.ReviewLayout.IsWide.Should().BeTrue();
        changes.Clear();
        vm.ReviewLayout.UpdateWidth(520);
        changes.Should().BeEquivalentTo(new[] { "IsWide", "CardSpan", "ProposalColumn", "ProposalRow" });
        changes.Clear();
        vm.ReviewLayout.UpdateWidth(759);
        changes.Should().BeEmpty("resizing within the same mode must not relayout every item");

        var name = new string('x', 160) + ".S01E01.en.srt";
        vm.MatchedFiles.Add(Review(source.FilePath, "Breaking Bad - S01E01 - Pilot.mkv", Guid.Empty));
        vm.MatchedFiles.Add(Review(Path.GetFullPath("companion.srt"), name, Guid.Empty));
        vm.PairedReviewRows[0].Should().BeSameAs(original);
        vm.PairedReviewRows[1].DisplayDestinationFileName.Should().Be(name);
        vm.PairedReviewRows.Should().OnlyContain(pair =>
            pair.ReviewLayout == vm.ReviewLayout && pair.ReviewLayout.ProposalRow == 1);
        original.IsIncluded = true;
        vm.ReviewLayout.UpdateWidth(760);
        vm.PairedReviewRows.Should().OnlyContain(pair =>
            pair.ReviewLayout.CardSpan == 1 && pair.ReviewLayout.ProposalColumn == 1 && pair.ReviewLayout.ProposalRow == 0);
        original.IsIncluded.Should().BeTrue();
    }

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

            var videoRow = vm.PairedReviewRows.Single(pair => pair.CurrentPath == video);
            var original = vm.PairedReviewRows.Single(pair => pair.CurrentPath == subtitle);
            var originalId = original.Review!.RowId;
            original.Source.Should().BeNull();
            original.IsReviewMatched.Should().BeTrue();
            original.IsIncluded.Should().BeTrue();
            original.IsIncluded = false;
            vm.SelectedReviewedFileCount.Should().Be(0);
            vm.OriginalFiles.Single().IsSelected.Should().BeTrue();
            var origin = new ReviewShortcutOrigin(original, "PairedInclusionCheckBox");
            origin.TryFollowRemoval(vm.PairedReviewRows, videoRow).Should().BeFalse();

            var displaced = false;
            vm.PairedReviewRows.CollectionChanged += (_, change) =>
            {
                if (change.OldItems?.Contains(original) == true)
                    displaced = origin.TryFollowRemoval(vm.PairedReviewRows, videoRow);
            };
            await vm.MatchCommand.ExecuteAsync(null);

            displaced.Should().BeTrue("WinUI transfers focus to the surviving video item on removal");
            original.CurrentPath.Should().BeEmpty();
            var replacement = vm.PairedReviewRows.Single(pair => pair.CurrentPath == subtitle);
            replacement.Should().NotBeSameAs(original);
            replacement.Source.Should().BeNull();
            replacement.Review!.RowId.Should().NotBe(originalId);
            replacement.IsReviewMatched.Should().BeTrue();
            replacement.IsIncluded.Should().BeTrue();
            vm.SelectedReviewedFileCount.Should().Be(2);
            vm.HasCompletedBatch.Should().BeFalse();
            (await File.ReadAllTextAsync(video)).Should().Be(Path.GetFileName(video));
            (await File.ReadAllTextAsync(subtitle)).Should().Be(Path.GetFileName(subtitle));
            origin.ResolveRow(vm.PairedReviewRows).Should().BeSameAs(replacement);
            new[] { "RemovePairedFileButton", "PairedInclusionCheckBox", "ChooseMatchButton" }
                .Where(origin.MatchesControl).Should().Equal("PairedInclusionCheckBox");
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
        var replacement = new PairedReviewItemViewModel(null, Review(firstPath, "New name.srt", Guid.Empty));
        var source = new PairedReviewItemViewModel(Source(firstPath), null);
        var origin = new ReviewShortcutOrigin(first, "PairedInclusionCheckBox");

        first.Update(null, null);

        origin.ResolveRow([second, source]).Should().BeNull();
        origin.ResolveRow([second, source, replacement]).Should().BeSameAs(replacement);
        var duplicate = new PairedReviewItemViewModel(null, Review(firstPath, "Duplicate.srt", Guid.Empty));
        origin.ResolveRow([duplicate, replacement]).Should().BeNull("an ambiguous regenerated row is not a safe origin");
    }

    [Fact]
    public void ReviewShortcutOrigin_SourceRows_KeepTheirIdentityEvenWhenAPathIsReused()
    {
        var path = Path.GetFullPath("movie.mkv");
        var original = new PairedReviewItemViewModel(Source(path), null);
        var duplicate = new PairedReviewItemViewModel(Source(path), null);
        var origin = new ReviewShortcutOrigin(original, "PairedInclusionCheckBox");

        original.Update(original.Source, Review(path, "reviewed.mkv", Guid.Empty));
        origin.ResolveRow([duplicate, original]).Should().BeSameAs(original);
        origin.ResolveRow([duplicate]).Should().BeNull();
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
            vm.PrimaryAction.Should().Be(RenamePrimaryAction.AddFiles);
            vm.AddFiles([clean, uncertain]);
            vm.PrimaryAction.Should().Be(RenamePrimaryAction.Match);
            vm.OriginalFiles.Should().OnlyContain(row => row.IsSelected);
            vm.AreAllRowsIncluded.Should().BeTrue();

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Single(row => row.FilePath == clean).IsSelected.Should().BeTrue();
            vm.MatchedFiles.Single(row => row.FilePath == uncertain).IsSelected.Should().BeFalse();
            vm.SelectedReviewedFileCount.Should().Be(1);
            vm.AreAllReviewedFilesSelected.Should().BeNull();
            vm.FileCountDisplay.Should().Be("2 source files · Ready to Move 1 file · 1 valid unchecked");
            vm.PrimaryAction.Should().Be(RenamePrimaryAction.Apply);
            vm.ApplyButtonLabel.Should().Be("Apply (1)");

            vm.SetReviewedFilesSelected(false);
            vm.SelectedReviewedFileCount.Should().Be(0);
            vm.FileCountDisplay.Should().Be("2 source files · Ready to Move 0 files · 2 valid unchecked");

            vm.MatchedFiles[1].IsSelected = true;
            vm.SelectedReviewedFileCount.Should().Be(1);
            vm.FileCountDisplay.Should().Be("2 source files · Ready to Move 1 file · 1 valid unchecked");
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
            var first = vm.PairedReviewRows.Single(pair => pair.Source!.FilePath == firstPath);
            var second = vm.PairedReviewRows.Single(pair => pair.Source!.FilePath == secondPath);

            first.Review.Should().BeNull();
            vm.MoveReviewRowDownCommand.CanExecute(first.Source).Should().BeTrue();
            vm.RevealReviewRowCommand.CanExecute(first.Source).Should().BeTrue();
            vm.RemoveSelectedCommand.CanExecute(second.Key).Should().BeTrue();

            vm.MoveReviewRowDownCommand.Execute(first.Source);
            vm.OriginalFiles.Select(row => row.FilePath)
                .Should().Equal(secondPath, firstPath);
            vm.RemoveSelectedCommand.Execute(second.Key);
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
    public void UnifiedInclusionControl_UsesSourceBeforeReviewAndApplyAfterReview()
    {
        var source = Source(@"C:\Incoming\movie.mkv");
        source.IsSelected = true;
        var pair = new PairedReviewItemViewModel(source, null);

        pair.IsIncluded.Should().BeTrue();
        pair.IsIncluded = false;
        source.IsSelected.Should().BeFalse();
        pair.CanChangeInclusion.Should().BeTrue();

        var review = Review(source.FilePath, "Movie.mkv", Guid.Empty);
        pair.Update(source, review);

        pair.Key.Should().Be(source.RowKey).And.Be(review.RowKey);
        pair.IsIncluded.Should().BeFalse();
        pair.IsIncluded = true;
        review.IsSelected.Should().BeTrue();
        source.IsSelected.Should().BeFalse(
            "review inclusion is the only visible selection once a preview exists");
        pair.CanChangeInclusion.Should().BeTrue();
        pair.InclusionAutomationName.Should().Be(review.MatchSelectionAutomationName);

        review.ReviewState = MatchReviewState.Conflict;
        review.IsMatched = false;
        pair.CanChangeInclusion.Should().BeFalse();
    }

    [Fact]
    public void RemoveFile_CommandRemovesOneKeyWithoutChangingOtherInclusions()
    {
        var first = Source(@"C:\Incoming\first.mkv");
        var second = Source(@"C:\Incoming\second.mkv");
        first.IsSelected = true;
        second.IsSelected = true;
        var vm = new HomeViewModel();
        vm.OriginalFiles.Add(first);
        vm.OriginalFiles.Add(second);

        vm.RemoveSelectedCommand.Execute(first.RowKey);

        vm.OriginalFiles.Should().ContainSingle()
            .Which.Should().BeSameAs(second);
        second.IsSelected.Should().BeTrue();
    }

    [Fact]
    public void RemoveFile_CommandWithoutStableRowKey_DoesNotRemoveCheckedRows()
    {
        var first = Source(@"C:\Incoming\first.mkv");
        var second = Source(@"C:\Incoming\second.mkv");
        first.IsSelected = true;
        second.IsSelected = true;
        var vm = new HomeViewModel();
        vm.OriginalFiles.Add(first);
        vm.OriginalFiles.Add(second);

        vm.RemoveSelectedCommand.Execute(null);

        vm.OriginalFiles.Should().Equal(first, second);
    }

    [Fact]
    public void RemoveFile_CompletedMovedRow_UsesStableOriginalKey()
    {
        var originalPath = @"C:\Incoming\movie.mkv";
        var movedPath = @"D:\Library\Movie (2026).mkv";
        var source = Source(originalPath);
        source.MarkCompleted(movedPath, RenameAction.Move, moveSource: true);
        var vm = new HomeViewModel();
        vm.OriginalFiles.Add(source);
        var review = Review(originalPath, "Movie (2026).mkv", Guid.Empty);
        review.MarkCompleted(movedPath, RenameAction.Move, moveSource: false);
        vm.MatchedFiles.Add(review);

        var pair = vm.PairedReviewRows.Should().ContainSingle().Subject;
        pair.Key.Should().Be(source.RowKey)
            .And.Be(review.RowKey);

        vm.RemoveSelectedCommand.Execute(pair.Key);

        vm.OriginalFiles.Should().BeEmpty();
        vm.MatchedFiles.Should().BeEmpty();
        vm.PairedReviewRows.Should().BeEmpty();
    }

    [Fact]
    public async Task ReAdd_CompletedMoveAtOriginalPath_KeepsDistinctRowsAndRemovalTargetsOnlyReaddedFile()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_pair_readd_").FullName;
        try
        {
            var originalPath = await CreateFileAsync(root, "movie.mkv");
            var movedPath = Path.Combine(root, "library", "Movie (2026).mkv");
            Directory.CreateDirectory(Path.GetDirectoryName(movedPath)!);
            File.Move(originalPath, movedPath);
            var source = Source(movedPath);
            source.FilePath = originalPath;
            source.MarkCompleted(movedPath, RenameAction.Move, moveSource: true);
            var review = Review(originalPath, "Movie (2026).mkv", Guid.Empty);
            review.MarkCompleted(movedPath, RenameAction.Move, moveSource: false);
            var vm = new HomeViewModel();
            vm.OriginalFiles.Add(source);
            vm.MatchedFiles.Add(review);

            await File.WriteAllTextAsync(originalPath, "genuinely new file");
            vm.AddFiles([originalPath]);

            vm.OriginalFiles.Should().HaveCount(2);
            vm.PairedReviewRows.Should().HaveCount(2);
            vm.PairedReviewRows.Select(pair => pair.Key)
                .Should().OnlyHaveUniqueItems();
            var completedPair = vm.PairedReviewRows.Single(pair =>
                pair.Source!.FilePath == movedPath);
            var readdedPair = vm.PairedReviewRows.Single(pair =>
                pair.Source!.FilePath == originalPath);
            readdedPair.Should().NotBeSameAs(completedPair);
            completedPair.CurrentPath.Should().Be(movedPath);
            readdedPair.CurrentPath.Should().Be(originalPath);

            readdedPair.Source!.IsSelected = false;
            completedPair.Source!.IsSelected = true;
            vm.RemoveSelectedCommand.Execute(readdedPair.Key);

            vm.OriginalFiles.Should().ContainSingle()
                .Which.Should().BeSameAs(source);
            source.IsSelected.Should().BeTrue();
            source.CurrentPath.Should().Be(movedPath);
            vm.MatchedFiles.Should().ContainSingle()
                .Which.Should().BeSameAs(review);
            vm.PairedReviewRows.Should().ContainSingle()
                .Which.Should().BeSameAs(completedPair);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PairedReview_ProviderDisplay_NormalizesCasingWithoutChangingIdentity()
    {
        var review = Review(@"C:\Incoming\movie.mkv", "Movie.mkv", Guid.Empty);
        review.ProviderSource = "tvmaze";
        review.ProviderId = "42";
        review.MatchIdentity = "Series";

        review.DisplayProviderSource.Should().Be("TVmaze");
        review.ProviderSource.Should().Be("tvmaze");
        review.MatchIdentityDisplay.Should().Be("Series · TVmaze #42");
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
    public void RowActionAvailability_SourceOnlyAndUnresolvedRowsOfferOnlyListActions()
    {
        var first = Source(@"C:\Incoming\first.mkv");
        var second = Source(@"C:\Incoming\second.mkv");
        var unresolved = Review(second.FilePath, "Unresolved.mkv", Guid.Empty);
        unresolved.MatchIdentity = string.Empty;
        var vm = new HomeViewModel();
        vm.OriginalFiles.Add(first);
        vm.OriginalFiles.Add(second);
        vm.MatchedFiles.Add(unresolved);

        var sourceOnly = vm.GetRowActionAvailability(
            vm.PairedReviewRows.Single(pair => ReferenceEquals(pair.Source, first)));
        var withoutReview = vm.GetRowActionAvailability(
            vm.PairedReviewRows.Single(pair => ReferenceEquals(pair.Review, unresolved)));

        sourceOnly.Should().Be(new RowActionAvailability(
            EditMatch: false,
            EditDestination: false,
            Rematch: false,
            MoveUp: false,
            MoveDown: true,
            Reveal: true,
            Remove: true));
        withoutReview.EditMatch.Should().BeFalse();
        withoutReview.EditDestination.Should().BeFalse();
        withoutReview.Rematch.Should().BeFalse();
        withoutReview.MoveUp.Should().BeTrue();
        withoutReview.MoveDown.Should().BeFalse();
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

    private const string EpisodeTitleNote =
        "Episode title was adjusted for safe file naming: 'Cat's in the Bag...' became 'Cat's in the Bag'";

    [Fact]
    public void SafeNamingNote_ReadyRow_IsInformationalAndStaysReady()
    {
        var source = Source(@"C:\Incoming\Breaking.Bad.S01E02.mkv");
        var review = Review(source.FilePath, "Breaking Bad - S01E02 - Cat's in the Bag.mkv", success: true, EpisodeTitleNote);

        var pair = new PairedReviewItemViewModel(source, review);

        pair.IsReviewMatched.Should().BeTrue();
        pair.ReviewStatusLabel.Should().Be("Ready");
        pair.CanResolveConflict.Should().BeFalse();
        pair.HasPreviewWarning.Should().BeFalse();
        pair.PreviewWarning.Should().BeEmpty();
        pair.HasPreviewNote.Should().BeTrue();
        pair.PreviewNote.Should().Be(EpisodeTitleNote);
        pair.PreviewNoteDetails.Should().Be(Lines(
            "Episode title was changed to make a valid file name.",
            "Original: Cat's in the Bag...",
            "New: Cat's in the Bag",
            "Why: Windows file names cannot end with a dot or a space.",
            string.Empty,
            "This is only a note. The file can still be renamed."));
        review.PreviewWarning.Should().Be(EpisodeTitleNote, "the original and adjusted titles stay intact");
        review.AutomationName.Should().EndWith(", note: " + EpisodeTitleNote).And.NotContain("warning:");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SafeNamingNote_TrueConflict_KeepsTheErrorAlongsideAnyNote(bool withNote)
    {
        const string conflict = @"Destination already exists: C:\Library\Breaking Bad - S01E02 - Cat's in the Bag.mkv";
        var source = Source(@"C:\Incoming\Breaking.Bad.S01E02.mkv");
        var review = Review(
            source.FilePath,
            "Breaking Bad - S01E02 - Cat's in the Bag.mkv",
            success: false,
            withNote ? [EpisodeTitleNote, conflict] : [conflict]);

        var pair = new PairedReviewItemViewModel(source, review);

        review.ReviewState.Should().Be(MatchReviewState.Conflict);
        pair.ReviewStatusLabel.Should().Be("Conflict");
        pair.CanResolveConflict.Should().BeTrue();
        pair.CanReplaceConflict.Should().BeTrue();
        pair.HasPreviewWarning.Should().BeTrue();
        pair.PreviewWarning.Should().Be(conflict);
        pair.HasPreviewNote.Should().Be(withNote);
        pair.PreviewNote.Should().Be(withNote ? EpisodeTitleNote : string.Empty);
        if (withNote)
            pair.PreviewNoteDetails.Should().StartWith("Episode title was changed").And.NotContain("already exists");
        else
            pair.PreviewNoteDetails.Should().BeEmpty("a blocking error is not a naming note");
        review.AutomationName.Should().Contain(", warning: " + conflict);
        if (withNote)
            review.AutomationName.Should().EndWith(", note: " + EpisodeTitleNote);
        else
            review.AutomationName.Should().NotContain("note:");
    }

    [Fact]
    public void SafeNamingNote_QuotingConflictWords_DoesNotTurnAnErrorIntoAConflict()
    {
        const string note =
            "Episode title was adjusted for safe file naming: 'Destination/Conflict' became 'Destination-Conflict'";
        var review = Review(
            @"C:\Incoming\Show.S01E01.mkv",
            "Show.S01E01.mkv",
            success: false,
            ["Pattern produced empty result", note]);

        review.ReviewState.Should().Be(MatchReviewState.Error);
        review.CanResolveConflict.Should().BeFalse();
        review.DisplayPreviewWarning.Should().Be("Pattern produced empty result");
        review.DisplayPreviewNote.Should().Be(note);
    }

    [Theory]
    [InlineData("Who: Me / You", "Who Me - You", "Windows file names cannot contain \\ / : * ? \" < > | or control characters.")]
    [InlineData("Tab\there", "Tab-here", "Windows file names cannot contain \\ / : * ? \" < > | or control characters.")]
    [InlineData("Cat's in the Bag... ", "Cat's in the Bag", "Windows file names cannot end with a dot or a space.")]
    [InlineData("nul.mkv", "nul-.mkv", "Windows reserves this name for a device, such as CON or NUL.")]
    public void SafeNamingNote_Details_ExplainEachRuleInPlainWords(string original, string adjusted, string reason)
    {
        // The parser only accepts the real sanitizer output, so a wrong adjusted value leaves no details.
        var review = Review(
            @"C:\Incoming\Show.S01E01.mkv",
            "Show.S01E01.mkv",
            success: true,
            SafeNamingAdjustment.Format("Episode title", original, adjusted));

        review.DisplayPreviewNoteDetails.Should().Be(Lines(
            "Episode title was changed to make a valid file name.",
            $"Original: {original}",
            $"New: {adjusted}",
            $"Why: {reason}",
            string.Empty,
            "This is only a note. The file can still be renamed."));
    }

    [Fact]
    public void SafeNamingNote_Details_ListEveryAdjustmentAndEveryReason()
    {
        var review = Review(
            @"C:\Incoming\Show.S01E01.mkv",
            "Show.S01E01.mkv",
            success: true,
            [
                SafeNamingAdjustment.Format("Series name", "CON.", "CON-"),
                SafeNamingAdjustment.Format("Episode title", "Who?", "Who-")
            ]);

        review.DisplayPreviewNoteDetails.Should().Be(Lines(
            "Series name was changed to make a valid file name.",
            "Original: CON.",
            "New: CON-",
            "Why: Windows file names cannot end with a dot or a space.",
            "Why: Windows reserves this name for a device, such as CON or NUL.",
            string.Empty,
            "Episode title was changed to make a valid file name.",
            "Original: Who?",
            "New: Who-",
            "Why: Windows file names cannot contain \\ / : * ? \" < > | or control characters.",
            string.Empty,
            "This is only a note. The file can still be renamed."));
    }

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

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

    private static FileItemViewModel Review(
        string path,
        string name,
        bool success,
        params string[] warnings) =>
        FileItemViewModel.FromPreview(new FileOrganizationResult(
            path,
            Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, name),
            1,
            MediaType.TvSeries,
            warnings,
            success,
            new MatchIdentity(
                MediaType.TvSeries,
                "Show",
                2026,
                1,
                2,
                "Episode",
                "fixture",
                "42")));

    private static async Task<string> CreateFileAsync(string root, string name)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllTextAsync(path, name);
        return path;
    }
}
