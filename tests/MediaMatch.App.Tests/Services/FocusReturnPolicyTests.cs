using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class FocusReturnPolicyTests
{
    [Theory]
    [InlineData("AddFilesButton", true, false, true)]
    [InlineData("ExportHistoryButton", true, false, true)]
    [InlineData("AddFilesButton", true, true, false)]
    [InlineData("ExportHistoryButton", true, true, false)]
    [InlineData("PART_PaneToggleButton", false, true, false)]
    [InlineData("HistorySearchBox", false, false, false)]
    public void ShouldRestore_CommandRelocationIsNotDeliberateInput(
        string id, bool fallback, bool userIntervened, bool expected) =>
        FocusReturnPolicy.ShouldRestore(true, id, true, false, true, fallback, userIntervened)
            .Should().Be(expected);

    [Fact]
    public void ShouldRestore_UserMovedToAnotherUsableControl_DoesNotRestore()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "PairedReviewList",
                focusedIsUsable: true,
                isCapturedElement: false,
                restoreCapturedElement: true)
            .Should().BeFalse();
    }

    [Fact]
    public void ShouldRestore_CurrentFocusIsNull_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: false,
                focusedAutomationId: null,
                focusedIsUsable: false,
                isCapturedElement: false,
                restoreCapturedElement: true)
            .Should().BeTrue();
    }

    [Fact]
    public void ShouldRestore_CurrentFocusIsBackButton_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: FocusReturnPolicy.NavigationBackAutomationId,
                focusedIsUsable: true,
                isCapturedElement: false,
                restoreCapturedElement: true)
            .Should().BeTrue();
    }

    // Production shape: WinUI TitleBar template parts carry only x:Name, so
    // AutomationProperties.GetAutomationId returns "" and UIA falls back to Name.
    [Theory]
    [InlineData("", "PART_BackButton")]
    [InlineData(null, "PART_BackButton")]
    [InlineData("", "PART_PaneToggleButton")]
    [InlineData(null, "PART_PaneToggleButton")]
    public void ShouldRestore_FocusOnUnnamedTitleBarPart_Restores(
        string? automationId,
        string name)
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: FocusReturnPolicy.ResolveFocusIdentity(
                    automationId,
                    name),
                focusedIsUsable: true,
                isCapturedElement: false,
                restoreCapturedElement: true)
            .Should().BeTrue();
    }

    [Theory]
    [InlineData("MatchPreviewButton", "MatchPreviewButton", "MatchPreviewButton")]
    [InlineData("MatchPreviewButton", "PART_BackButton", "MatchPreviewButton")]
    [InlineData("MatchPreviewButton", null, "MatchPreviewButton")]
    [InlineData("", "PART_BackButton", "PART_BackButton")]
    [InlineData(null, "PART_PaneToggleButton", "PART_PaneToggleButton")]
    [InlineData("", "", "")]
    [InlineData(null, null, "")]
    public void ResolveFocusIdentity_PrefersAutomationIdThenName(
        string? automationId,
        string? name,
        string expected)
    {
        FocusReturnPolicy.ResolveFocusIdentity(automationId, name)
            .Should().Be(expected);
    }

    [Theory]
    [InlineData("ChooseMatchButton", "ChooseMatchButton", "MatchPreviewButton", "ChooseMatchButton")]
    [InlineData("", "ChooseMatchButton", "MatchPreviewButton", "ChooseMatchButton")]
    [InlineData("", "", "MatchPreviewButton", "MatchPreviewButton")]
    [InlineData(null, null, "ChooseMatchButton", "ChooseMatchButton")]
    public void ResolveCandidateIdentity_PrefersIdentityThenFallback(
        string? automationId,
        string? name,
        string fallbackAutomationId,
        string expected)
    {
        FocusReturnPolicy.ResolveCandidateIdentity(
                automationId,
                name,
                fallbackAutomationId)
            .Should().Be(expected);
    }

    [Theory]
    [InlineData(false, false, false, false, false, false, false)]
    [InlineData(true, false, false, false, false, false, true)]
    [InlineData(true, false, true, true, false, true, true)]
    [InlineData(true, false, true, false, true, true, false)]
    [InlineData(true, false, true, true, true, false, false)]
    [InlineData(true, true, true, true, true, true, true)]
    [InlineData(true, true, true, false, true, true, false)]
    [InlineData(true, true, true, true, false, true, false)]
    [InlineData(true, true, true, true, true, false, false)]
    public void IsUsableFocusedElement_ClassifiesFocusedElement(
        bool hasElement,
        bool isControl,
        bool isFrameworkElement,
        bool isLoaded,
        bool isEnabled,
        bool isVisible,
        bool expected)
    {
        FocusReturnPolicy.IsUsableFocusedElement(
                hasElement,
                isControl,
                isFrameworkElement,
                isLoaded,
                isEnabled,
                isVisible)
            .Should().Be(expected);
    }

    [Fact]
    public void ShouldRestore_UsableFocusWithoutAnyIdentity_DoesNotRestore()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: FocusReturnPolicy.ResolveFocusIdentity(
                    "",
                    ""),
                focusedIsUsable: true,
                isCapturedElement: false,
                restoreCapturedElement: true)
            .Should().BeFalse();
    }

    [Fact]
    public void Select_CapturedUnnamedPaneToggle_IsSkipped()
    {
        var target = FocusReturnPolicy.Select(
            new FocusReturnCandidate<string>(
                FocusReturnPolicy.ResolveFocusIdentity(
                    "",
                    "PART_PaneToggleButton"),
                "pane-toggle",
                IsAvailable: true),
            new FocusReturnCandidate<string>(
                "PairedReviewList",
                "review",
                IsAvailable: true));

        target.Should().Be("review");
    }

    [Fact]
    public void ShouldRestore_CurrentFocusIsUnusable_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "HistorySessionList",
                focusedIsUsable: false,
                isCapturedElement: false,
                restoreCapturedElement: true)
            .Should().BeTrue();
    }

    [Fact]
    public void ShouldRestore_CapturedElementStillFocusedAfterSuccess_Restores()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "MatchPreviewButton",
                focusedIsUsable: true,
                isCapturedElement: true,
                restoreCapturedElement: true)
            .Should().BeTrue();
    }

    [Fact]
    public void ShouldRestore_CapturedElementStillFocusedAfterFailure_DoesNotRestore()
    {
        FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "UndoSelectedSessionButton",
                focusedIsUsable: true,
                isCapturedElement: true,
                restoreCapturedElement: false)
            .Should().BeFalse();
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
