using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeWorkflowStateTests
{
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(2, true, false)]
    public void CanMatch_ReflectsLoadedFilesAndProcessing(
        int fileCount,
        bool isProcessing,
        bool expected)
    {
        HomeWorkflowState.CanMatch(fileCount, isProcessing).Should().Be(expected);
    }

    [Theory]
    [InlineData(0, false, RenamePrimaryAction.AddFiles)]
    [InlineData(2, false, RenamePrimaryAction.Match)]
    [InlineData(2, true, RenamePrimaryAction.Apply)]
    public void GetPrimaryAction_UsesTheOneAvailableNextStep(
        int fileCount,
        bool canApply,
        RenamePrimaryAction expected) =>
        HomeWorkflowState.GetPrimaryAction(fileCount, canApply).Should().Be(expected);

    [Theory]
    [InlineData(false, false, true, 1, true, false)]
    [InlineData(true, true, true, 1, true, false)]
    [InlineData(true, false, false, 1, true, false)]
    [InlineData(true, false, true, 0, true, false)]
    [InlineData(true, false, true, 1, false, false)]
    [InlineData(true, false, true, 1, true, true)]
    public void CanApply_RequiresReviewedPlanAndSelection(
        bool hasApprovedPlan,
        bool isProcessing,
        bool actionMatchesApprovedPlan,
        int selectedReviewedFileCount,
        bool isActionAvailable,
        bool expected)
    {
        HomeWorkflowState.CanApply(
            hasApprovedPlan,
            isProcessing,
            actionMatchesApprovedPlan,
            selectedReviewedFileCount,
            isActionAvailable).Should().Be(expected);
    }

    [Fact]
    public void GetGuidance_WithNoSelectedRows_ExplainsHowToEnableApply()
    {
        var guidance = HomeWorkflowState.GetGuidance(
            fileCount: 2,
            matchedCount: 2,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: true,
            isActionAvailable: true);

        guidance.Title.Should().Be("Step 3 of 4: Review");
        guidance.Message.Should().Contain("Tick at least one reviewed row");
    }

    [Fact]
    public void GetGuidance_WithNoFiles_ProvidesScreenReaderFriendlyFirstStep()
    {
        var guidance = HomeWorkflowState.GetGuidance(
            fileCount: 0,
            matchedCount: 0,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: false,
            isActionAvailable: true);

        guidance.Title.Should().Be("Step 1 of 4: Add files");
        guidance.Message.Should().NotContain("→");
    }

    [Fact]
    public void GetGuidance_WithUnavailableAction_UsesAccurateSingleGuidance()
    {
        var guidance = HomeWorkflowState.GetGuidance(
            fileCount: 2,
            matchedCount: 2,
            selectedReviewedFileCount: 1,
            isProcessing: false,
            hasApprovedPlan: true,
            isActionAvailable: false);

        guidance.Title.Should().Be("File action unavailable");
        guidance.Message.Should().Be(HomeWorkflowState.UnavailableActionMessage);
    }

    [Theory]
    [InlineData(0, 1, HomeWorkflowSeverity.Error)]
    [InlineData(1, 1, HomeWorkflowSeverity.Warning)]
    [InlineData(1, 0, HomeWorkflowSeverity.Success)]
    public void GetSeverity_UsesValidAndReviewCounts(
        int matchedCount,
        int needsReviewCount,
        HomeWorkflowSeverity expected)
    {
        HomeWorkflowState.GetSeverity(
            fileCount: 2,
            matchedCount,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: true,
            isActionAvailable: true,
            needsReviewCount: needsReviewCount)
            .Should().Be(expected);
    }

    [Fact]
    public void GetGuidance_WithMixedPlan_ExplainsThatOnlyValidRowsAreApplyReady()
    {
        var guidance = HomeWorkflowState.GetGuidance(
            fileCount: 2,
            matchedCount: 1,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: true,
            isActionAvailable: true,
            needsReviewCount: 1);

        guidance.Title.Should().Be("Review required");
        guidance.Message.Should().Contain("Apply is limited").And.Contain("valid rows");
    }

    [Fact]
    public void GetGuidance_AllRowsAlreadyOrganized_IsInformationalAndActionable()
    {
        var guidance = HomeWorkflowState.GetGuidance(
            fileCount: 2,
            matchedCount: 0,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: true,
            isActionAvailable: true,
            alreadyOrganizedCount: 2);
        var severity = HomeWorkflowState.GetSeverity(
            fileCount: 2,
            matchedCount: 0,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: true,
            isActionAvailable: true,
            alreadyOrganizedCount: 2);

        guidance.Title.Should().Be("Already organized");
        guidance.Message.Should().Be(
            "These files are already at their reviewed destinations, so there is nothing to apply. " +
            "Add other files or change the pattern or output folder, then choose Match.");
        severity.Should().Be(HomeWorkflowSeverity.Informational);
    }

    [Fact]
    public void GetGuidance_AfterFailedApply_RemainsErrorUntilRematch()
    {
        var guidance = HomeWorkflowState.GetGuidance(
            fileCount: 2,
            matchedCount: 1,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: false,
            isActionAvailable: true,
            hasFailedApplication: true);
        var severity = HomeWorkflowState.GetSeverity(
            fileCount: 2,
            matchedCount: 1,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: false,
            isActionAvailable: true,
            hasFailedApplication: true);

        guidance.Title.Should().Be("Apply failed");
        severity.Should().Be(HomeWorkflowSeverity.Error);
    }

    [Fact]
    public void UnavailableActionMessage_IsFriendlyAndOmitsIssueReferences()
    {
        HomeWorkflowState.UnavailableActionMessage.Should()
            .Be("The selected file action isn't available. Use Move, Copy, Hardlink, or Symlink.");
        HomeWorkflowState.UnavailableActionMessage.Should().NotMatchRegex(@"\(#\d+\)");
    }

    [Theory]
    [InlineData(1, 0, "Test Plan complete — 1 valid row, 0 failed rows; no files changed.")]
    [InlineData(2, 1, "Test Plan complete — 2 valid rows, 1 failed row; no files changed.")]
    public void FormatTestPlanResult_UsesConsistentPluralization(
        int validCount,
        int failedCount,
        string expected)
    {
        HomeWorkflowState.FormatTestPlanResult(validCount, failedCount).Should().Be(expected);
    }

    [Theory]
    [InlineData(0.8499, 0, true, false)]
    [InlineData(0.85, 0, true, true)]
    [InlineData(1, 1, true, false)]
    [InlineData(1, 0, false, false)]
    public void IsSafeForInitialSelection_RequiresCleanHighConfidenceSuccess(
        double confidence,
        int warningCount,
        bool success,
        bool expected)
    {
        var warnings = Enumerable.Range(0, warningCount)
            .Select(index => $"warning {index}")
            .ToArray();
        var result = new FileOrganizationResult(
            @"C:\Incoming\episode.mkv",
            @"D:\Library\Episode.mkv",
            (float)confidence,
            MediaType.TvSeries,
            warnings,
            success,
            success
                ? new MatchIdentity(
                    MediaType.TvSeries,
                    "Series",
                    null,
                    1,
                    1,
                    "Episode",
                    "TVmaze",
                    "42")
                : null);

        HomeWorkflowState.IsSafeForInitialSelection(result).Should().Be(expected);
    }

    [Theory]
    [InlineData("1.0.0+0123456789", "v1.0.0")]
    [InlineData("0.3.0-preview.2+0123456789", "v0.3.0-preview.2")]
    [InlineData("v0.3.0-preview.2", "v0.3.0-preview.2")]
    [InlineData(null, "v0.0.0")]
    public void FormatDisplayVersion_UsesInformationalVersionWithoutCommit(
        string? informationalVersion,
        string expected)
    {
        AppVersionFormatter.FormatDisplayVersion(informationalVersion).Should().Be(expected);
    }
}
