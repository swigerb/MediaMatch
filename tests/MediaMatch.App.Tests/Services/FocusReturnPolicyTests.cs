using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class FocusReturnPolicyTests
{
    private readonly FocusReturnPolicy _policy = new();

    [Fact]
    public void ShouldFocusHandoff_OnlyUninterruptedPreviewCanMoveFocusToTheRow()
    {
        var origin = new object();
        _policy.ShouldFocusHandoff(origin, origin, false, false).Should().BeTrue();
        _policy.ShouldFocusHandoff(null, null, false, false).Should().BeTrue();
        _policy.ShouldFocusHandoff(origin, new object(), false, false).Should().BeFalse();
        _policy.ShouldFocusHandoff(origin, origin, true, false).Should().BeFalse(
            "the console can be visible before its queued input focus runs");
        _policy.ShouldFocusHandoff(origin, origin, false, true).Should().BeFalse();

        _policy.ObserveInput(isDialogInput: false);
        _policy.ShouldFocusHandoff(origin, origin, false, false).Should().BeFalse(
            "returning to the same control must not undo an intentional move during preview");
    }

    [Theory]
    [InlineData("MatchPreviewButton", "AddFilesButton", false, "MatchPreviewButton")]
    [InlineData("MatchPreviewButton", "PART_BackButton", false, "MatchPreviewButton")]
    [InlineData("ChooseMatchButton", "AddFilesButton", false, "ChooseMatchButton")]
    [InlineData("MatchByProviderIdButton", null, false, "MatchByProviderIdButton")]
    [InlineData("RevertSessionButton", "ExportHistoryButton", false, "RevertSessionButton")]
    [InlineData("RevertCheckedFilesButton", "ExportHistoryButton", false, "RevertCheckedFilesButton")]
    [InlineData("RevertBatchButton", "PART_PaneToggleButton", false, "RevertBatchButton")]
    [InlineData("MatchPreviewButton", "PairedInclusionCheckBox", true, "PairedInclusionCheckBox")]
    [InlineData("MatchPreviewButton", "ChooseMatchButton", true, "ChooseMatchButton")]
    [InlineData("RevertBatchButton", "PairedReviewList", true, "PairedReviewList")]
    [InlineData("MatchPreviewButton", null, true, "MatchPreviewButton")]
    public void ResolveInvoker_OnlyShortcutsUsePreviousFocus(
        string button, string? focused, bool isShortcut, string expected)
    {
        FocusReturnPolicy.ResolveInvoker(button, focused, isShortcut).Should().Be(expected);
    }

    [Theory]
    [InlineData("", true, true)]
    [InlineData("AddFilesButton", true, true)]
    [InlineData("PairedInclusionCheckBox", true, true)]
    [InlineData("ExportHistoryButton", true, true)]
    [InlineData("ExportHistoryButton", true, false)]
    [InlineData("OpenCompletedFolderButton", true, true)]
    [InlineData("HistoryRevertResultDismiss", true, false)]
    [InlineData("RevertCheckedFilesButton", true, false)]
    [InlineData("PART_BackButton", false, true)]
    [InlineData("PART_PaneToggleButton", false, true)]
    public void ShouldRestore_AutomaticDisplacementButNotDeliberateNavigationToSameControl(
        string focusedId, bool isCommandFallback, bool restoreCapturedElement)
    {
        bool ShouldRestore() => _policy.ShouldRestore(
            hasFocusedElement: true,
            focusedAutomationId: focusedId,
            focusedIsUsable: true,
            isCapturedElement: false,
            restoreCapturedElement: restoreCapturedElement,
            isCommandFallback: isCommandFallback);

        _policy.ObserveInput(isDialogInput: true);
        _policy.ObserveInput(isDialogInput: true);
        ShouldRestore().Should().BeTrue();

        _policy.ObserveInput(isDialogInput: false);
        _policy.ObserveInput(isDialogInput: true);
        ShouldRestore().Should().BeFalse();
    }

    [Fact]
    public void ShouldRestore_UserMovedDuringOperation_LaterFocusChurnDoesNotReclaimFocus()
    {
        _policy.ObserveInput(isDialogInput: false);
        _policy.ShouldRestore(
            hasFocusedElement: true,
            focusedAutomationId: "MatchPreviewButton",
            focusedIsUsable: true,
            isCapturedElement: true,
            restoreCapturedElement: true).Should().BeFalse();
    }

    [Fact]
    public void IsUsableFocusedElement_LoadedPageOrFrame_IsNotAnActionableDestination()
    {
        FocusReturnPolicy.IsUsableFocusedElement(
            hasElement: true,
            isControl: true,
            isFrameworkElement: true,
            isLoaded: true,
            isEnabled: true,
            isVisible: true,
            isPageOrFrame: true).Should().BeFalse();
    }

    [Fact]
    public void ShouldRestore_UserMovedToAnotherUsableControl_DoesNotRestore()
    {
        _policy.ShouldRestore(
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
        _policy.ShouldRestore(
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
        _policy.ShouldRestore(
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
        _policy.ShouldRestore(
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
        _policy.ShouldRestore(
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
        _policy.ShouldRestore(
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
        _policy.ShouldRestore(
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
        _policy.ShouldRestore(
                hasFocusedElement: true,
                focusedAutomationId: "RevertSessionButton",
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

    [Theory]
    [InlineData("RevertBatchButton", true, true, "RevertBatchButton")]
    [InlineData("RevertBatchButton", false, true, "MatchPreviewButton")]
    [InlineData("RevertBatchButton", false, false, "ChooseMatchButton")]
    [InlineData("PairedInclusionCheckBox", true, true, "PairedInclusionCheckBox")]
    [InlineData("PairedInclusionCheckBox", false, true, "MatchPreviewButton")]
    [InlineData("PART_PaneToggleButton", true, true, "MatchPreviewButton")]
    public void OrderReviewTargets_UndoKeepsUsableOriginOrReturnsToReview(
        string origin, bool canReturn, bool canMatch, string expected)
    {
        var targets = FocusReturnPolicy.OrderReviewTargets(
            Candidate(origin, canReturn),
            default,
            Candidate("MatchPreviewButton", canMatch),
            Candidate("ChooseMatchButton"),
            Candidate("PairedReviewList"));

        targets.First().Should().Be(expected);
        targets.Last().Should().Be("PairedReviewList");
    }

    [Fact]
    public void OrderReviewTargets_RecycledManualInvoker_PrefersAffectedRowOverOtherFiles()
    {
        FocusReturnPolicy.OrderReviewTargets(
            Candidate("recycled", false),
            Candidate("affected-row"),
            Candidate("MatchPreviewButton"),
            Candidate("other-row"),
            Candidate("PairedReviewList"))
            .Should().Equal("affected-row", "MatchPreviewButton", "other-row", "PairedReviewList");
    }

    [Theory]
    [InlineData("RevertSessionButton")]
    [InlineData("RevertCheckedFilesButton")]
    public void OrderHistoryTargets_OnlyCurrentSuccessMayTargetResult_EvenIfOldDismissIsAvailable(string button)
    {
        var revert = Candidate(button);
        IEnumerable<string> Targets(bool success) => FocusReturnPolicy.OrderHistoryTargets(
            success,
            Candidate("HistoryRevertResultDismiss"),
            revert,
            Candidate("session"),
            Candidate("HistorySessionList"),
            Candidate("RevertSessionButton"),
            Candidate("HistorySearchBox"));

        Targets(true).Should().Equal("HistoryRevertResultDismiss", "session",
            "HistorySessionList", "RevertSessionButton", "HistorySearchBox");
        Targets(false).Should().Equal(new[] { button, "session", "HistorySessionList",
            "RevertSessionButton", "HistorySearchBox" }.Distinct());
    }

    [Theory]
    [InlineData(true, true, true, "session")]
    [InlineData(false, true, true, "HistorySessionList")]
    [InlineData(false, false, true, "RevertSessionButton")]
    [InlineData(false, false, false, "HistorySearchBox")]
    public void OrderHistoryTargets_MissingCapture_UsesFilteredSessionThenListActionSearch(
        bool hasContainer, bool hasList, bool canRevert, string expected)
    {
        FocusReturnPolicy.OrderHistoryTargets(
            showResult: false,
            Candidate("HistoryRevertResultDismiss"),
            default,
            Candidate("session", hasContainer),
            Candidate("HistorySessionList", hasList),
            Candidate("RevertSessionButton", canRevert),
            Candidate("HistorySearchBox"))
            .First().Should().Be(expected);
    }

    private static FocusReturnCandidate<string> Candidate(string id, bool available = true) =>
        new(id, id, available);
}
