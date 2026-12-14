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

    private static ConsoleOutputFollowState SettledAtBottom()
    {
        var state = new ConsoleOutputFollowState();
        state.OnEntriesChanged(0, 0);
        state.OnLayoutUpdated(400, 400);
        state.OnLayoutUpdated(400, 400).Should().Be(ConsoleOutputSettleAction.Settled);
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
