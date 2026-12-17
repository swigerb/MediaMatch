using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class FocusReturnPolicyTests
{
    [Fact]
    public void ShouldRestore_UserMovedToAnotherUsableControl_DoesNotRestore()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "PairedReviewList",
                focusedIsUsable: true,
                isCapturedElement: false)
            .Should().BeFalse();
    }

    [Fact]
    public void ShouldRestore_CurrentFocusIsNull_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: false,
                focusedAutomationId: null,
                focusedIsUsable: false,
                isCapturedElement: false)
            .Should().BeTrue();
    }

    [Fact]
    public void ShouldRestore_CurrentFocusIsBackButton_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: FocusReturnPolicy.NavigationBackAutomationId,
                focusedIsUsable: true,
                isCapturedElement: false)
            .Should().BeTrue();
    }

    [Fact]
    public void ShouldRestore_CurrentFocusIsUnusable_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "HistorySessionList",
                focusedIsUsable: false,
                isCapturedElement: false)
            .Should().BeTrue();
    }

    [Fact]
    public void ShouldRestore_CapturedElementStillFocused_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "MatchPreviewButton",
                focusedIsUsable: true,
                isCapturedElement: true)
            .Should().BeTrue();
    }

    [Fact]
    public void Select_UsableCapturedElement_PrefersItOverMatchButton()
    {
        var target = FocusReturnPolicy.Select(
            new FocusReturnCandidate<string>(
                "ChooseMatchButton",
                "captured-row",
                IsAvailable: true),
            new FocusReturnCandidate<string>(
                "MatchPreviewButton",
                "match",
                IsAvailable: true));

        target.Should().Be("captured-row");
    }

    [Fact]
    public void Select_UnusableCapturedElement_FallsThroughToNextCandidate()
    {
        var target = FocusReturnPolicy.Select(
            new FocusReturnCandidate<string>(
                "ChooseMatchButton",
                "captured-row",
                IsAvailable: false),
            new FocusReturnCandidate<string>(
                "MatchPreviewButton",
                "match",
                IsAvailable: true));

        target.Should().Be("match");
    }

    [Fact]
    public void Select_AvailableInvoker_ReturnsInvoker()
    {
        var target = FocusReturnPolicy.Select(
            new FocusReturnCandidate<string>(
                "MatchPreviewButton",
                "match",
                IsAvailable: true),
            new FocusReturnCandidate<string>(
                "ChooseMatchButton",
                "row",
                IsAvailable: true));

        target.Should().Be("match");
    }

    [Fact]
    public void Select_MissingInvokerOrRow_SkipsBackAndUsesInReviewFallback()
    {
        var target = FocusReturnPolicy.Select(
            new FocusReturnCandidate<string>(
                "MatchPreviewButton",
                "match",
                IsAvailable: false),
            new FocusReturnCandidate<string>(
                "ChooseMatchButton",
                "row",
                IsAvailable: false),
            new FocusReturnCandidate<string>(
                "PART_BackButton",
                "back",
                IsAvailable: true),
            new FocusReturnCandidate<string>(
                "PairedReviewList",
                "review",
                IsAvailable: true));

        target.Should().Be("review");
    }

    [Theory]
    [InlineData(0, 2, 0)]
    [InlineData(1, 2, 1)]
    [InlineData(2, 2, 1)]
    [InlineData(-1, 2, 0)]
    [InlineData(0, 0, null)]
    public void SelectHistorySessionIndex_UsesNearestRemainingSession(
        int previousIndex,
        int availableCount,
        int? expected)
    {
        FocusReturnPolicy
            .SelectHistorySessionIndex(previousIndex, availableCount)
            .Should().Be(expected);
    }
}
