using FluentAssertions;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class ConsoleOutputFollowStateTests
{
    [Fact]
    public void OnEntriesChanged_WhileNotFollowing_ThenBottomViewChange_ResumesFollowing()
    {
        var state = ScrolledUpByUser();

        state.OnEntriesChanged(verticalOffset: 80, scrollableHeight: 400)
            .Should().BeFalse();
        state.OnViewChanged(
                verticalOffset: 400,
                scrollableHeight: 400,
                isIntermediate: false)
            .Should().BeTrue();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
    }

    [Fact]
    public void OnViewChanged_UnmarkedAwayFromBottom_StopsFollowing()
    {
        var state = SettledAtBottom();

        state.OnViewChanged(verticalOffset: 80, scrollableHeight: 400, isIntermediate: false)
            .Should().BeFalse();

        state.IsFollowing.Should().BeFalse();
        state.OnEntriesChanged(80, 400).Should()
            .BeFalse("an AT/manual scroll away from the bottom must not start a settle");
        state.IsSettlePending.Should().BeFalse();
    }

    [Fact]
    public void OnViewChanged_UnmarkedIntermediateScrollUp_StopsFollowingOnFinalChange()
    {
        var state = SettledAtBottom();

        state.OnViewChanged(verticalOffset: 200, scrollableHeight: 400, isIntermediate: true)
            .Should().BeFalse();
        state.OnViewChanged(verticalOffset: 80, scrollableHeight: 400, isIntermediate: false)
            .Should().BeFalse();

        state.IsFollowing.Should().BeFalse();
        state.IsSettlePending.Should().BeFalse();
    }

    [Fact]
    public void OnViewChanged_ProgrammaticScrollShortOfGrownExtent_KeepsFollowing()
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(verticalOffset: 0, scrollableHeight: 0).Should().BeTrue();

        // A ChangeView aimed at the stale ScrollableHeight lands 300 DIP above the freshly grown extent.
        state.MarkFollowOwnedScroll();
        state.OnViewChanged(verticalOffset: 40, scrollableHeight: 340, isIntermediate: false).Should().BeFalse();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
        state.OnEntriesChanged(40, 340).Should().BeTrue("later appends must still be followed");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(40)]
    public void OnViewChanged_AfterMarkedScrollMovesDownOrStays_ShortOfBottom_KeepsFollowing(
        double finalOffset)
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(verticalOffset: 20, scrollableHeight: 300).Should().BeTrue();

        state.MarkFollowOwnedScroll();
        state.OnViewChanged(verticalOffset: 40, scrollableHeight: 400, isIntermediate: false)
            .Should().BeFalse();
        state.OnViewChanged(
                verticalOffset: finalOffset,
                scrollableHeight: 400,
                isIntermediate: false)
            .Should().BeFalse();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
    }

    [Fact]
    public void OnViewChanged_TrimOrExtentGrowth_KeepsFollowing()
    {
        var state = SettledAtBottom();
        state.OnEntriesChanged(verticalOffset: 388, scrollableHeight: 400).Should().BeTrue();

        state.OnViewChanged(verticalOffset: 360, scrollableHeight: 400, isIntermediate: false)
            .Should().BeFalse();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
    }

    [Fact]
    public void OnViewChanged_UserScrollsUp_StopsFollowingAndKeepsPosition()
    {
        var state = SettledAtBottom();

        state.OnUserScrollInput();
        state.OnViewChanged(verticalOffset: 120, scrollableHeight: 400, isIntermediate: true).Should().BeFalse();
        state.IsFollowing.Should().BeFalse("an in-flight user scroll must not be fought");
        state.OnViewChanged(80, 400, isIntermediate: false);

        state.IsFollowing.Should().BeFalse();
        state.OnEntriesChanged(80, 400).Should().BeFalse("new output must not move a reader away from earlier output");
        state.OnLayoutUpdated(80, 460).Should().Be(ConsoleOutputSettleAction.None);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnViewChanged_ReturnsToBottom_ResumesFollowing(bool userInput)
    {
        var state = ScrolledUpByUser();

        if (userInput)
            state.OnUserScrollInput();
        state.OnViewChanged(verticalOffset: 392, scrollableHeight: 400, isIntermediate: false)
            .Should().BeTrue("a settle starts so output that arrived meanwhile is revealed");

        state.IsFollowing.Should().BeTrue();
        state.OnEntriesChanged(392, 400).Should().BeTrue();
    }

    [Fact]
    public void OnCommandSubmitted_WhileScrolledUp_ResumesFollowing()
    {
        var state = ScrolledUpByUser();

        state.OnCommandSubmitted().Should().BeTrue();

        state.IsFollowing.Should().BeTrue();
        state.OnLayoutUpdated(80, 400).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
    }

    [Fact]
    public void OnOutputCleared_WhileScrolledUp_ResumesFollowing()
    {
        var state = ScrolledUpByUser();

        state.OnOutputCleared();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeFalse();
        state.OnEntriesChanged(0, 0).Should().BeTrue();
    }

    [Fact]
    public void OnLayoutUpdated_ExtentKeepsGrowing_GivesUpAfterBoundedPasses()
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(0, 0);
        var actions = new List<ConsoleOutputSettleAction>();

        for (var pass = 0; pass < 100; pass++)
        {
            var action = state.OnLayoutUpdated(verticalOffset: pass * 10, scrollableHeight: 1_000 + pass * 50);
            actions.Add(action);
            if (action is ConsoleOutputSettleAction.GaveUp)
                break;
        }

        actions.Should().HaveCount(ConsoleOutputFollowState.MaxSettlePasses + 1);
        actions[0].Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
        actions.Skip(1).SkipLast(1).Should().AllBeEquivalentTo(ConsoleOutputSettleAction.ScrollToBottom);
        actions[^1].Should().Be(ConsoleOutputSettleAction.GaveUp);
        state.IsSettlePending.Should().BeFalse();
        state.IsFollowing.Should().BeTrue("giving up a settle does not leave follow mode");
    }

    [Fact]
    public void OnLayoutUpdated_ReachesBottom_SettlesAfterStablePasses()
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(0, 0);

        state.OnLayoutUpdated(0, 300).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
        state.OnLayoutUpdated(250, 340).Should().Be(ConsoleOutputSettleAction.ScrollToBottom);
        state.OnLayoutUpdated(340, 340).Should().Be(ConsoleOutputSettleAction.Wait);
        state.OnLayoutUpdated(340, 340).Should().Be(ConsoleOutputSettleAction.Settled);
        state.OnLayoutUpdated(340, 340).Should().Be(ConsoleOutputSettleAction.None);
    }

    [Fact]
    public void OnLayoutUpdated_UserInputWithoutViewChange_StopsWaitingAfterBoundedPasses()
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(0, 0);
        state.OnUserScrollInput();

        for (var pass = 0; pass < ConsoleOutputFollowState.MaxUserInputWaitPasses; pass++)
            state.OnLayoutUpdated(0, 300).Should().Be(ConsoleOutputSettleAction.Wait);

        state.OnLayoutUpdated(0, 300).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
        state.IsFollowing.Should().BeTrue("a tap or a wheel at the end is not a scroll away from the bottom");
    }

    [Fact]
    public void OnLayoutUpdated_UserScrolledAwayDuringSettle_CancelsSettle()
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(0, 0);
        state.OnLayoutUpdated(0, 300);

        state.OnUserScrollInput();
        state.OnViewChanged(100, 300, isIntermediate: true);

        state.OnLayoutUpdated(100, 300).Should().Be(ConsoleOutputSettleAction.Cancelled);
        state.IsSettlePending.Should().BeFalse();
    }

    [Fact]
    public void OnEntriesChanged_StaleUserInputAtBottom_IsDiscarded()
    {
        var state = SettledAtBottom();
        state.OnUserScrollInput();

        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.OnViewChanged(40, 460, isIntermediate: false);

        state.IsFollowing.Should().BeTrue("the input did not move the view, so the later programmatic change is not the user's");
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, double.NaN, true)]
    [InlineData(388, 400, true)]
    [InlineData(387, 400, false)]
    public void IsAtBottom_UsesTolerance(double offset, double scrollable, bool expected) =>
        ConsoleOutputFollowState.IsAtBottom(offset, scrollable).Should().Be(expected);

    [Fact]
    public void OnViewChanged_TopEntryMovesEarlierWhileFollowScrollPending_StopsFollowing()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.OnLayoutUpdated(400, 440, topEntryIndex: 50).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
        state.MarkFollowOwnedScroll();

        // A UIA ScrollPattern scroll-up has no input event and arrives while the follow scroll is in flight.
        state.OnViewChanged(verticalOffset: 200, scrollableHeight: 440, isIntermediate: false, topEntryIndex: 45)
            .Should().BeFalse();

        state.IsFollowing.Should().BeFalse();
        state.IsSettlePending.Should().BeFalse();
        state.OnEntriesChanged(200, 480).Should().BeFalse("streamed output must not pull the reader back");
        state.IsSettlePending.Should().BeFalse();
    }

    [Fact]
    public void OnViewChanged_TopEntryMovesEarlierWhileEntriesChangePending_StopsFollowing()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();

        state.OnViewChanged(verticalOffset: 200, scrollableHeight: 440, isIntermediate: false, topEntryIndex: 45)
            .Should().BeFalse();

        state.IsFollowing.Should().BeFalse();
        state.IsSettlePending.Should().BeFalse();
        state.OnEntriesChanged(200, 480).Should().BeFalse();
        state.IsSettlePending.Should().BeFalse();
    }

    [Fact]
    public void OnLayoutUpdated_TopEntryMovesEarlierBeforeViewChanged_CancelsSettleWithoutScrolling()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();

        state.OnLayoutUpdated(200, 440, topEntryIndex: 45).Should().Be(ConsoleOutputSettleAction.Cancelled);
        state.OnViewChanged(verticalOffset: 200, scrollableHeight: 440, isIntermediate: false, topEntryIndex: 45)
            .Should().BeFalse();

        state.IsFollowing.Should().BeFalse();
        state.OnEntriesChanged(200, 480).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnViewChanged_ScrollUpWithinTopEntryWhileMarkerPending_StopsFollowing(bool followScrollPending)
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.OnLayoutUpdated(400, 440, topEntryIndex: 50, topEntryInset: 30)
            .Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
        if (followScrollPending)
            state.MarkFollowOwnedScroll();
        else
            state.OnEntriesChanged(400, 440).Should().BeTrue();

        // A UIA ScrollPattern line-up inside one wrapped entry leaves the same entry at the top.
        state.OnViewChanged(verticalOffset: 380, scrollableHeight: 440, isIntermediate: false, topEntryIndex: 50, topEntryInset: 10)
            .Should().BeFalse();

        state.IsFollowing.Should().BeFalse();
        state.IsSettlePending.Should().BeFalse();
        state.OnEntriesChanged(380, 480).Should().BeFalse("streamed output must not pull the reader back");
    }

    [Fact]
    public void OnViewChanged_OffsetDropsWithVisibleContentUnchanged_KeepsFollowing()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.OnLayoutUpdated(400, 440, topEntryIndex: 50, topEntryInset: 30)
            .Should().Be(ConsoleOutputSettleAction.RevealLastEntry);

        // A virtualized extent re-estimate moves the offset but leaves the same content at the top.
        state.OnViewChanged(verticalOffset: 250, scrollableHeight: 300, isIntermediate: false, topEntryIndex: 50, topEntryInset: 30)
            .Should().BeFalse();

        state.IsFollowing.Should().BeTrue();
        state.OnLayoutUpdated(250, 300, topEntryIndex: 50, topEntryInset: 30)
            .Should().Be(ConsoleOutputSettleAction.ScrollToBottom);
    }

    [Fact]
    public void OnEntriesTrimmed_StalePositionBeforeLayout_IsIgnoredUntilLayout()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.OnEntriesTrimmed();

        // Before the trim's layout pass the host still reports the pre-trim index plus the raised trim counter.
        state.OnViewChanged(verticalOffset: 380, scrollableHeight: 440, isIntermediate: false, topEntryIndex: 51)
            .Should().BeFalse();
        state.OnLayoutUpdated(380, 440, topEntryIndex: 50).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
    }

    [Fact]
    public void OnEntriesTrimmed_ScrollUpBeforeTrimLayout_IsDetectedAtLayout()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.OnEntriesTrimmed();

        state.OnViewChanged(verticalOffset: 200, scrollableHeight: 440, isIntermediate: false, topEntryIndex: 46)
            .Should().BeFalse();
        state.OnLayoutUpdated(200, 440, topEntryIndex: 45).Should().Be(ConsoleOutputSettleAction.Cancelled);

        state.IsFollowing.Should().BeFalse();
    }

    [Fact]
    public void OnCommandSubmitted_AfterScrollingUp_ForgetsStalePosition()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnViewChanged(verticalOffset: 200, scrollableHeight: 400, isIntermediate: false, topEntryIndex: 40)
            .Should().BeFalse();
        state.IsFollowing.Should().BeFalse();

        // While not following, a trim leaves the recorded position stale; the reader then scrolls further up.
        state.OnEntriesChanged(200, 440).Should().BeFalse();
        state.OnEntriesTrimmed();
        state.OnViewChanged(verticalOffset: 100, scrollableHeight: 440, isIntermediate: false, topEntryIndex: 30);

        state.OnCommandSubmitted().Should().BeTrue();
        state.OnLayoutUpdated(100, 440, topEntryIndex: 30).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
        state.IsFollowing.Should().BeTrue();
    }

    [Fact]
    public void OnCommandSubmitted_WithUnknownTopViewChange_ResumesBeforeEarlierKnownLayout()
    {
        var state = SettledAtBottom(topEntryIndex: 1, topEntryInset: 3900);

        state.OnViewChanged(
                verticalOffset: 0,
                scrollableHeight: 4000,
                isIntermediate: false,
                topEntryIndex: ConsoleOutputFollowState.UnknownTopEntryIndex,
                topEntryInset: 0);

        state.OnCommandSubmitted().Should().BeTrue();
        state.OnLayoutUpdated(
                verticalOffset: 0,
                scrollableHeight: 4000,
                topEntryIndex: 0,
                topEntryInset: 0)
            .Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
        state.IsFollowing.Should().BeTrue();
    }

    [Fact]
    public void OnLayoutUpdated_DeferredUnknownManualJumpToEarlierIndex_CancelsAppends()
    {
        var state = SettledAtBottom(topEntryIndex: 1, topEntryInset: 3900);
        state.OnEntriesChanged(verticalOffset: 0, scrollableHeight: 4000).Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();

        state.OnViewChanged(
                verticalOffset: 0,
                scrollableHeight: 4000,
                isIntermediate: false,
                topEntryIndex: ConsoleOutputFollowState.UnknownTopEntryIndex,
                topEntryInset: 0);

        state.OnLayoutUpdated(
                verticalOffset: 0,
                scrollableHeight: 4000,
                topEntryIndex: 0,
                topEntryInset: 0)
            .Should().Be(ConsoleOutputSettleAction.Cancelled);
        state.IsFollowing.Should().BeFalse();
        state.OnEntriesChanged(0, 4000).Should().BeFalse();
    }

    [Fact]
    public void OnViewChanged_UnknownJumpWhenSettled_DefersLayoutThenStopsAtEarlierPosition()
    {
        var state = SettledAtBottom(topEntryIndex: 1, topEntryInset: 3900);

        state.OnViewChanged(
                verticalOffset: 0,
                scrollableHeight: 4000,
                isIntermediate: false,
                topEntryIndex: ConsoleOutputFollowState.UnknownTopEntryIndex,
                topEntryInset: 0)
            .Should().BeTrue("an unknown top position must request layout while the known position is pending");

        state.IsFollowing.Should().BeTrue();
        state.OnLayoutUpdated(
                verticalOffset: 0,
                scrollableHeight: 4000,
                topEntryIndex: 0,
                topEntryInset: 0)
            .Should().Be(ConsoleOutputSettleAction.Cancelled);
        state.IsFollowing.Should().BeFalse();
        state.OnEntriesChanged(0, 4000).Should().BeFalse();
    }

    [Fact]
    public void OnViewChanged_FollowOwnedUnknownThenKnownPosition_KeepsFollowing()
    {
        var state = SettledAtBottom(topEntryIndex: 1);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.MarkFollowOwnedScroll();

        state.OnViewChanged(
                verticalOffset: 0,
                scrollableHeight: 4000,
                isIntermediate: false,
                topEntryIndex: ConsoleOutputFollowState.UnknownTopEntryIndex,
                topEntryInset: 0)
            .Should().BeFalse();

        state.OnViewChanged(
                verticalOffset: 3900,
                scrollableHeight: 4000,
                isIntermediate: false,
                topEntryIndex: 1,
                topEntryInset: 0)
            .Should().BeFalse();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
        state.OnEntriesChanged(3900, 4000).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnViewChanged_TrimShiftsOffsetUpWithSameAbsoluteTop_KeepsFollowing(bool entriesChangePending)
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 360, scrollableHeight: 400).Should().BeTrue();
        if (!entriesChangePending)
            state.OnViewChanged(360, 400, isIntermediate: false, topEntryIndex: 50);

        // RemoveAt(0) with KeepItemsInView moves the offset up by one item height; the same entry stays on top.
        state.OnViewChanged(verticalOffset: 320, scrollableHeight: 400, isIntermediate: false, topEntryIndex: 50)
            .Should().BeFalse();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
        state.OnLayoutUpdated(320, 400, topEntryIndex: 50).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);
    }

    [Fact]
    public void OnViewChanged_ExtentGrowthAndShortFollowScroll_WithTopIndex_KeepFollowing()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();
        state.OnViewChanged(400, 700, isIntermediate: false, topEntryIndex: 50).Should().BeFalse();
        state.OnLayoutUpdated(400, 700, topEntryIndex: 50).Should().Be(ConsoleOutputSettleAction.RevealLastEntry);

        // The follow scroll lands short of an extent that grew again.
        state.MarkFollowOwnedScroll();
        state.OnViewChanged(650, 900, isIntermediate: false, topEntryIndex: 58).Should().BeFalse();

        state.IsFollowing.Should().BeTrue();
        state.IsSettlePending.Should().BeTrue();
        state.OnLayoutUpdated(650, 900, topEntryIndex: 58).Should().Be(ConsoleOutputSettleAction.ScrollToBottom);
    }

    [Fact]
    public void OnViewChanged_TopIndexUnavailable_FallsBackToPendingMarkers()
    {
        var state = SettledAtBottom();
        state.OnEntriesChanged(verticalOffset: 400, scrollableHeight: 400).Should().BeTrue();

        state.OnViewChanged(
                verticalOffset: 200,
                scrollableHeight: 440,
                isIntermediate: false,
                topEntryIndex: ConsoleOutputFollowState.UnknownTopEntryIndex)
            .Should().BeFalse();

        state.IsFollowing.Should().BeTrue("without a top index the entries-change marker still owns this view change");
        state.IsSettlePending.Should().BeTrue();
    }

    [Fact]
    public void OnViewChanged_TopEntryMovesEarlierAfterReturningToBottom_ResumesThenStops()
    {
        var state = SettledAtBottom(topEntryIndex: 50);
        state.OnViewChanged(200, 400, isIntermediate: false, topEntryIndex: 45);
        state.IsFollowing.Should().BeFalse();

        state.OnViewChanged(400, 400, isIntermediate: false, topEntryIndex: 50).Should().BeTrue();
        state.IsFollowing.Should().BeTrue();

        state.OnOutputCleared();
        state.OnEntriesChanged(0, 0).Should().BeTrue();
        state.OnViewChanged(0, 400, isIntermediate: false, topEntryIndex: 0).Should().BeFalse();
        state.IsFollowing.Should().BeTrue("Clear forgets the previous top entry");
    }

    private static ConsoleOutputFollowState SettledAtBottom(
        int topEntryIndex = ConsoleOutputFollowState.UnknownTopEntryIndex,
        double topEntryInset = 0)
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(0, 0);
        state.OnLayoutUpdated(400, 400, topEntryIndex, topEntryInset);
        state.OnLayoutUpdated(400, 400, topEntryIndex, topEntryInset).Should().Be(ConsoleOutputSettleAction.Settled);
        return state;
    }

    private static ConsoleOutputFollowState ScrolledUpByUser()
    {
        var state = SettledAtBottom();
        state.OnUserScrollInput();
        state.OnViewChanged(80, 400, isIntermediate: false);
        state.IsFollowing.Should().BeFalse();
        return state;
    }
}
