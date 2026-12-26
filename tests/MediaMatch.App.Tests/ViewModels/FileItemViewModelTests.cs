using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FileItemViewModelTests
{
    [Fact]
    public void ConflictComparison_StaleCompletion_DoesNotOverwriteChangedDestination()
    {
        var source = @"C:\Media\Incoming\episode.mkv";
        var first = CreateConflictPreview(
            source,
            @"D:\Library\episode.mkv");
        var second = first with
        {
            NewPath = @"E:\Library\episode.mkv"
        };
        var item = FileItemViewModel.FromPreview(first);
        item.TryBeginConflictComparison().Should().BeTrue();
        var staleKey = item.ConflictComparisonKey!;

        item.UpdateFromPreview(second);
        item.TryBeginConflictComparison().Should().BeTrue();
        var currentKey = item.ConflictComparisonKey!;

        item.TryCompleteConflictComparison(
            staleKey,
            true,
            "old incoming",
            "old existing").Should().BeFalse();
        item.IncomingFileSummary.Should().StartWith("Loading");
        item.TryCompleteConflictComparison(
            currentKey,
            false,
            "new incoming",
            "new existing").Should().BeTrue();
        item.IncomingFileSummary.Should().Be("new incoming");
        item.ExistingFileSummary.Should().Be("new existing");
        item.DestinationFileExists.Should().BeFalse();
    }

    private static FileOrganizationResult CreateConflictPreview(
        string source,
        string destination) =>
        new(
            source,
            destination,
            1,
            MediaType.Movie,
            ["Destination already exists."],
            false,
            new MatchIdentity(
                MediaType.Movie,
                "Episode",
                2026,
                null,
                null,
                null,
                "fixture",
                "episode-1",
                ProviderKey: "fixture"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PreviewDestination_InvalidDestinationName_ReturnsSafeEmptyState(
        string? newFileName)
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = @"D:\Library",
            NewFileName = newFileName!
        };

        item.PreviewDestination.Should().BeEmpty();
        item.PreviewDestinationFileName.Should().BeEmpty();
        item.PreviewDestinationFolder.Should().BeEmpty();
        item.DestinationAutomationName.Should().Be("No proposed destination");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PreviewDestination_WithoutDestinationFolder_FallsBackToSourceFolder(string? newFolder)
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = newFolder!,
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"C:\Media\Incoming\Episode 01.mkv");
        item.PreviewDestinationFolder.Should().Be(@"C:\Media\Incoming");
        item.PreviewDestinationFileName.Should().Be("Episode 01.mkv");
    }

    [Fact]
    public void PreviewDestination_UncSource_UsesSourceFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"\\server\media\incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"\\server\media\incoming\Episode 01.mkv");
        item.PreviewDestinationFolder.Should().Be(@"\\server\media\incoming");
    }

    [Fact]
    public void PreviewDestination_RelativeSource_UsesRelativeFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"incoming\episode.mkv",
            NewFolder = @"reviewed",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(
            Path.Combine("reviewed", "Episode 01.mkv"));
    }

    [Fact]
    public void DestinationProperties_ChangingNewFolder_RaiseNotifications()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };
        var changedProperties = new HashSet<string>();
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
                changedProperties.Add(args.PropertyName);
        };

        item.NewFolder = @"D:\Library";

        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestination));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFileName));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFolder));
        changedProperties.Should().Contain(nameof(FileItemViewModel.DestinationAutomationName));
        item.PreviewDestination.Should().Be(@"D:\Library\Episode 01.mkv");
    }

    [Fact]
    public void DestinationProperties_ChangingDestinationName_RaiseNotifications()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = @"D:\Library",
            NewFileName = "old.mkv"
        };
        var changedProperties = new HashSet<string>();
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
                changedProperties.Add(args.PropertyName);
        };

        item.NewFileName = "new.mkv";

        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestination));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFileName));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFolder));
        changedProperties.Should().Contain(nameof(FileItemViewModel.DestinationAutomationName));
        item.PreviewDestination.Should().Be(@"D:\Library\new.mkv");
    }

    [Fact]
    public void DestinationProperties_ChangingSourcePath_RaiseNotifications()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };
        var changedProperties = new HashSet<string>();
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
                changedProperties.Add(args.PropertyName);
        };

        item.FilePath = @"C:\Media\Other\episode.mkv";

        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestination));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFileName));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFolder));
        changedProperties.Should().Contain(nameof(FileItemViewModel.DestinationAutomationName));
        item.PreviewDestination.Should().Be(@"C:\Media\Other\Episode 01.mkv");
    }

    [Fact]
    public void PreviewDestination_WithoutNewFolder_UsesSourceFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"C:\Media\Incoming\Episode 01.mkv");
    }

    [Fact]
    public void PreviewDestination_WithNewFolder_UsesReviewedFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = @"D:\Library\Series\Season 01",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"D:\Library\Series\Season 01\Episode 01.mkv");
        item.PreviewDestinationFileName.Should().Be("Episode 01.mkv");
        item.PreviewDestinationFolder.Should().Be(@"D:\Library\Series\Season 01");
        item.DestinationAutomationName.Should()
            .Be(@"Proposed destination: D:\Library\Series\Season 01\Episode 01.mkv");
    }

    [Fact]
    public void MarkCompleted_Move_UsesCurrentPathAndRestoresOriginalOnUndo()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            OriginalFileName = "episode.mkv",
            NewFolder = @"D:\Library",
            NewFileName = "Episode 01.mkv",
            IsMatched = true
        };

        item.MarkCompleted(
            @"D:\Library\Episode 01.mkv",
            RenameAction.Move,
            moveSource: true);

        item.IsCompleted.Should().BeTrue();
        item.IsPendingPreview.Should().BeFalse();
        item.IsReadyPreview.Should().BeFalse();
        item.CurrentPath.Should().Be(@"D:\Library\Episode 01.mkv");
        item.CurrentFileName.Should().Be("Episode 01.mkv");
        item.DisplayDestination.Should().Be(@"D:\Library\Episode 01.mkv");
        item.DestinationAutomationName.Should().Be(
            @"Current path: D:\Library\Episode 01.mkv");
        item.ReviewStatusLabel.Should().Be("Moved");
        item.AutomationName.Should().Contain("Moved, current path:");
        item.SourceAutomationName.Should().Contain("Moved, current path:");
        new PairedReviewItemViewModel(item, null).SourceStatusDisplay.Should().Be("Moved");

        item.ClearCompletedState(restoreOriginalPath: true);

        item.FilePath.Should().Be(@"C:\Media\Incoming\episode.mkv");
        item.IsCompleted.Should().BeFalse();
        item.ReviewStatusLabel.Should().Be("Ready");
        item.DestinationAutomationName.Should().StartWith("Proposed destination:");
    }

    [Fact]
    public void MarkCompleted_Copy_PreservesSourcePath()
    {
        var source = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            OriginalFileName = "episode.mkv"
        };
        var match = new FileItemViewModel
        {
            FilePath = source.FilePath,
            OriginalFileName = source.OriginalFileName,
            NewFolder = @"D:\Library",
            NewFileName = "Episode 01.mkv",
            IsMatched = true
        };

        match.MarkCompleted(
            @"D:\Library\Episode 01.mkv",
            RenameAction.Copy,
            moveSource: false);

        source.FilePath.Should().Be(@"C:\Media\Incoming\episode.mkv");
        source.CurrentPath.Should().Be(source.FilePath);
        match.FilePath.Should().Be(source.FilePath);
        match.CurrentPath.Should().Be(@"D:\Library\Episode 01.mkv");
    }

    [Fact]
    public void FromPreview_UsesIdentityThatProducedReviewedDestination()
    {
        var identity = new MatchIdentity(
            MediaType.Movie,
            "Bound Movie",
            2024,
            null,
            null,
            null,
            "TMDb",
            "42");
        var preview = new FileOrganizationResult(
            @"C:\Incoming\source.mkv",
            @"D:\Library\Bound Movie (2024)\Bound Movie (2024).mkv",
            0.97f,
            MediaType.Movie,
            [],
            true,
            identity);

        var row = FileItemViewModel.FromPreview(preview);

        row.NewFileName.Should().Be("Bound Movie (2024).mkv");
        row.NewFolder.Should().Be(@"D:\Library\Bound Movie (2024)");
        row.MatchIdentity.Should().Be("Bound Movie (2024)");
        row.ProviderSource.Should().Be("TMDb");
        row.ProviderId.Should().Be("42");
        row.IsMatched.Should().BeTrue();
    }

    [Fact]
    public void SourceAutomationName_FollowsMatchedRowStateInsteadOfAlwaysNoMatch()
    {
        var source = SourceRow();
        source.SourceAutomationName.Should().Be("show.s01e01.mkv, Video, pending match");

        var matched = MatchedRow(isMatched: true, confidence: 0.95);
        source.ApplySourceMatch(matched);
        source.SourceAutomationName.Should().Be(
            $"show.s01e01.mkv, Video, matched, {0.95:P0} confidence");

        source.ApplySourceMatch(MatchedRow(isMatched: false, confidence: 0.2));
        source.SourceAutomationName.Should().Be("show.s01e01.mkv, Video, no match");

        source.ApplySourceMatch(null);
        source.SourceAutomationName.Should().Be("show.s01e01.mkv, Video, pending match");
    }

    [Fact]
    public void MediaTypeDisplay_TvSeriesIsFriendlyWithoutChangingInternalValue()
    {
        var row = new FileItemViewModel
        {
            OriginalFileName = "show.s01e01.mkv",
            MediaType = nameof(MediaType.TvSeries),
            IsMatched = false
        };

        row.MediaType.Should().Be(nameof(MediaType.TvSeries));
        row.MediaTypeDisplay.Should().Be("TV Series");
        row.SourceAutomationName.Should().Contain("TV Series");
        row.AutomationName.Should().Contain("TV Series");
        row.AutomationName.Should().NotContain("TvSeries");
    }

    [Fact]
    public void ApplySourceMatch_StatusChange_RaisesSourceAutomationName()
    {
        var source = SourceRow();
        var changed = new List<string?>();
        source.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        source.ApplySourceMatch(MatchedRow(isMatched: true, confidence: 0.9));

        changed.Should().Contain(nameof(FileItemViewModel.SourceAutomationName));
    }

    [Fact]
    public void SelectionNames_SourceAndMatchCheckboxesAreDistinct()
    {
        var source = SourceRow();
        var matched = MatchedRow(isMatched: true, confidence: 0.95);

        source.SourceSelectionAutomationName.Should().Be("Select source file show.s01e01.mkv");
        matched.MatchSelectionAutomationName.Should().Be(
            "Select match show.s01e01.mkv to Show - S01E01 - Pilot.mkv");
        matched.MatchSelectionAutomationName.Should().NotBe(source.SourceSelectionAutomationName);
    }

    [Fact]
    public void MatchSelectionAutomationName_DestinationChange_IsRaisedAndUpdated()
    {
        var matched = MatchedRow(isMatched: true, confidence: 0.95);
        var changed = new List<string?>();
        matched.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        matched.NewFileName = "Show - S01E01 - Renamed.mkv";

        changed.Should().Contain(nameof(FileItemViewModel.MatchSelectionAutomationName));
        matched.MatchSelectionAutomationName.Should().EndWith("to Show - S01E01 - Renamed.mkv");
    }

    [Fact]
    public void AutomationName_PreviewWarningPresent_IsAnnouncedOnOneLine()
    {
        var matched = MatchedRow(isMatched: true, confidence: 0.95);
        var changed = new List<string?>();
        matched.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        matched.PreviewWarning = "Destination already exists." + Environment.NewLine + "Choose another name.";

        changed.Should().Contain(nameof(FileItemViewModel.AutomationName));
        matched.AutomationName.Should().EndWith(
            ", warning: Destination already exists. Choose another name.");

        matched.PreviewWarning = string.Empty;
        matched.AutomationName.Should().NotContain("warning");
    }

    [Fact]
    public void AutomationName_MatchedUnchangedName_AnnouncesMatchedState()
    {
        var row = new FileItemViewModel
        {
            OriginalFileName = "episode.mkv",
            NewFileName = "episode.mkv",
            MediaType = "Video",
            MatchConfidence = 0.95,
            IsMatched = true
        };

        row.AutomationName.Should().Be(
            $"episode.mkv, Video, matched, {0.95:P0} confidence");
    }

    [Fact]
    public void AutomationName_MatchedEmptyName_AnnouncesMatchedState()
    {
        var row = new FileItemViewModel
        {
            OriginalFileName = "episode.mkv",
            NewFileName = string.Empty,
            MediaType = "Video",
            MatchConfidence = 0.8,
            IsMatched = true
        };

        row.AutomationName.Should().Be(
            $"episode.mkv, Video, matched, {0.8:P0} confidence");
    }

    [Fact]
    public void AutomationName_NoMatch_AnnouncesNoMatch()
    {
        var row = new FileItemViewModel
        {
            OriginalFileName = "episode.mkv",
            NewFileName = "renamed.mkv",
            MediaType = "Video",
            MatchConfidence = 0.2,
            IsMatched = false,
            PreviewWarning = "No provider match"
        };

        row.AutomationName.Should().Be(
            "episode.mkv, Video, no match, warning: No provider match");
    }

    [Fact]
    public void FromPreview_AlreadyOrganized_UsesInformationalAccessibleState()
    {
        var path = @"C:\Media\Movie.mkv";
        var preview = new FileOrganizationResult(
            path,
            path,
            1,
            MediaType.Movie,
            ["A real preview warning.", FileOrganizationNoOp.Message],
            true,
            new MatchIdentity(
                MediaType.Movie,
                "Movie",
                2026,
                null,
                null,
                null,
                "fixture",
                "42"));
        var review = FileItemViewModel.FromPreview(preview, action: RenameAction.Copy);
        var source = SourceRow();

        source.ApplySourceMatch(review);

        review.ReviewStatusLabel.Should().Be("Already organized");
        review.PreviewWarning.Should().Be("A real preview warning.");
        review.AutomationName.Should().Be(
            "Movie.mkv, Movie, already organized, warning: A real preview warning.");
        source.SourceAutomationName.Should().Be(
            "show.s01e01.mkv, Video, already organized");
    }

    [Fact]
    public void AutomationName_RenamedMatchedRow_KeepsDestinationAndConfidence()
    {
        var row = new FileItemViewModel
        {
            OriginalFileName = "episode.mkv",
            NewFileName = "Episode 01.mkv",
            MediaType = "Video",
            MatchConfidence = 0.95,
            IsMatched = true
        };

        row.AutomationName.Should().Be(
            $"episode.mkv → Episode 01.mkv, Video, {0.95:P0} confidence");
    }

    [Fact]
    public void AutomationName_IsMatchedFlip_RaisesPropertyChanged()
    {
        var row = new FileItemViewModel
        {
            OriginalFileName = "episode.mkv",
            NewFileName = "episode.mkv",
            MediaType = "Video",
            MatchConfidence = 0.95,
            IsMatched = false
        };
        var changed = new List<string?>();
        row.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        row.IsMatched = true;

        changed.Should().Contain(nameof(FileItemViewModel.AutomationName));
        row.AutomationName.Should().Be(
            $"episode.mkv, Video, matched, {0.95:P0} confidence");
    }

    private static FileItemViewModel SourceRow() => new()
    {
        OriginalFileName = "show.s01e01.mkv",
        NewFileName = "show.s01e01.mkv",
        FilePath = @"C:\Media\show.s01e01.mkv",
        MediaType = "Video"
    };

    private static FileItemViewModel MatchedRow(bool isMatched, double confidence) => new()
    {
        OriginalFileName = "show.s01e01.mkv",
        NewFileName = "Show - S01E01 - Pilot.mkv",
        NewFolder = @"D:\TV\Show\Season 01",
        FilePath = @"C:\Media\show.s01e01.mkv",
        MediaType = "Video",
        MatchConfidence = confidence,
        IsMatched = isMatched
    };
}
