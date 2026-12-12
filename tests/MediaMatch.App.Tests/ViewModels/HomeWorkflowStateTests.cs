using FluentAssertions;
using MediaMatch.App.ViewModels;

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

    [Theory]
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
