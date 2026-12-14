#if MEDIAMATCH_UNO_LINUX
namespace MediaMatch.App.Linux.ViewModels;
#elif MEDIAMATCH_UNO_MACOS
namespace MediaMatch.App.macOS.ViewModels;
#else
namespace MediaMatch.App.ViewModels;
#endif

public enum ConsoleOutputSettleAction
{
    /// <summary>No settle is pending; stop observing layout.</summary>
    None,

    /// <summary>First post-layout pass: realize the last entry so a virtualized extent is measured.</summary>
    RevealLastEntry,

    /// <summary>Scroll to the post-layout <c>ScrollableHeight</c>.</summary>
    ScrollToBottom,

    /// <summary>User scroll input is in flight; do not fight it this pass.</summary>
    Wait,

    /// <summary>The view stayed at the bottom; stop observing layout.</summary>
    Settled,

    /// <summary>The bounded retry was exhausted; stop observing layout.</summary>
    GaveUp,

    /// <summary>Following was turned off by the user; stop observing layout.</summary>
    Cancelled
}

/// <summary>
/// Decides when the command console output follows new entries. Upward scrolling can leave follow mode,
/// including assistive-technology scrolling with no input event. Programmatic scrolls and extent growth
/// (which land short of a freshly grown extent) never do. Scrolling to the bottom runs after layout with a
/// bounded number of passes.
/// </summary>
/// <remarks>
/// When the pane can report which entry is at the top of the viewport as a trim-independent (absolute)
/// index, that index decides scroll provenance: only an earlier entry reaching the top is an upward move.
/// Trimming keeps the same absolute top, extent growth leaves it unchanged and follow scrolls move it later,
/// so a decrease is a manual or UIA ScrollPattern move even while a follow scroll or entry change is pending.
/// Without the index, offset direction and the pending markers are used instead.
/// </remarks>
public sealed class ConsoleOutputFollowState
{
    public const double BottomTolerance = 12;
    public const int MaxSettlePasses = 12;
    public const int RequiredBottomPasses = 2;
    public const int MaxUserInputWaitPasses = 3;
    public const int UnknownTopEntryIndex = -1;

    private bool _userScrollPending;
    private bool _followScrollPending;
    private bool _entriesChangePending;
    private bool _lastEntryRevealed;
    private int _passes;
    private int _bottomPasses;
    private int _userWaitPasses;
    private double _lastObservedVerticalOffset;
    private double _lastStableVerticalOffset;
    private int _lastTopEntryIndex = UnknownTopEntryIndex;

    public bool IsFollowing { get; private set; } = true;

    public bool IsSettlePending { get; private set; }

    public static bool IsAtBottom(double verticalOffset, double scrollableHeight) =>
        double.IsNaN(scrollableHeight) ||
        scrollableHeight <= 0 ||
        verticalOffset >= scrollableHeight - BottomTolerance;

    /// <summary>Wheel, scrollbar, touch or keyboard scrolling observed on the output list.</summary>
    public void OnUserScrollInput()
    {
        _userScrollPending = true;
        _userWaitPasses = 0;
    }

    /// <summary>A new command was submitted; always resume following.</summary>
    public bool OnCommandSubmitted()
    {
        IsFollowing = true;
        _userScrollPending = false;
        return BeginSettle();
    }

    public void OnOutputCleared()
    {
        IsFollowing = true;
        _userScrollPending = false;
        _lastObservedVerticalOffset = 0;
        _lastStableVerticalOffset = 0;
        _lastTopEntryIndex = UnknownTopEntryIndex;
        EndSettle();
    }

    /// <summary>
    /// Entries were added or trimmed. The offsets are the pre-layout values. Returns whether the pane should
    /// begin observing layout to settle at the bottom.
    /// </summary>
    public bool OnEntriesChanged(double verticalOffset, double scrollableHeight)
    {
        if (_userScrollPending && IsAtBottom(verticalOffset, scrollableHeight))
            _userScrollPending = false;

        _lastObservedVerticalOffset = verticalOffset;
        _lastStableVerticalOffset = verticalOffset;
        _entriesChangePending = IsFollowing;
        return RequestFollow();
    }

    /// <summary>Marks a scroll initiated by the console's own follow-settle path.</summary>
    public void MarkFollowOwnedScroll()
    {
        _followScrollPending = true;
    }

    /// <summary>The console was shown or its viewport changed; re-settle when following.</summary>
    public bool RequestFollow() => IsFollowing && BeginSettle();

    /// <param name="topEntryIndex">
    /// Absolute (trim-independent) index of the entry at the top of the viewport, or
    /// <see cref="UnknownTopEntryIndex"/> when the host cannot report it.
    /// </param>
    public bool OnViewChanged(
        double verticalOffset,
        double scrollableHeight,
        bool isIntermediate,
        int topEntryIndex = UnknownTopEntryIndex)
    {
        var atBottom = IsAtBottom(verticalOffset, scrollableHeight);
        var wasFollowing = IsFollowing;
        var topKnown = topEntryIndex >= 0 && _lastTopEntryIndex >= 0;
        var topMovedUp = !isIntermediate && topKnown && topEntryIndex < _lastTopEntryIndex;
        var movedUp = topKnown
            ? topMovedUp
            : !isIntermediate &&
              (verticalOffset < _lastStableVerticalOffset - BottomTolerance ||
               verticalOffset < _lastObservedVerticalOffset - BottomTolerance);
        _lastObservedVerticalOffset = verticalOffset;
        if (!isIntermediate)
            _lastStableVerticalOffset = verticalOffset;
        RecordTopEntryIndex(topEntryIndex, canMoveEarlier: !isIntermediate);

        if (topMovedUp && !atBottom)
        {
            // An earlier entry reached the top: this is a manual/UIA move, whatever programmatic change is pending.
            _userScrollPending = false;
            IsFollowing = false;
            EndSettle();
            return false;
        }

        if (_followScrollPending)
        {
            if (!isIntermediate)
                _followScrollPending = false;

            // A follow-owned scroll may land short when an extent is still growing.
            // It must not be interpreted as manual/AT scrolling.
            _entriesChangePending = false;
            return false;
        }

        if (_userScrollPending)
        {
            if (isIntermediate)
            {
                if (!atBottom)
                    IsFollowing = false;
                return false;
            }

            _userScrollPending = false;
            IsFollowing = atBottom;
        }
        else if (_entriesChangePending)
        {
            // Entry append/trim can generate ViewChanged offsets while layout clamps or grows the extent.
            if (!isIntermediate)
                _entriesChangePending = false;
            return false;
        }
        else if (!isIntermediate && atBottom)
        {
            IsFollowing = true;
        }
        else if (!isIntermediate && !atBottom && movedUp)
        {
            IsFollowing = false;
            if (IsSettlePending)
                EndSettle();
        }

        return IsFollowing && !wasFollowing && BeginSettle();
    }

    /// <param name="topEntryIndex">
    /// Absolute (trim-independent) index of the entry at the top of the viewport, or
    /// <see cref="UnknownTopEntryIndex"/> when the host cannot report it.
    /// </param>
    public ConsoleOutputSettleAction OnLayoutUpdated(
        double verticalOffset,
        double scrollableHeight,
        int topEntryIndex = UnknownTopEntryIndex)
    {
        _lastObservedVerticalOffset = verticalOffset;
        _lastStableVerticalOffset = verticalOffset;

        // Layout can run between an upward UIA scroll and its ViewChanged; it must not scroll the reader back.
        var topMovedUp = topEntryIndex >= 0 && _lastTopEntryIndex >= 0 && topEntryIndex < _lastTopEntryIndex;
        RecordTopEntryIndex(topEntryIndex, canMoveEarlier: true);
        if (topMovedUp && !IsAtBottom(verticalOffset, scrollableHeight))
        {
            _userScrollPending = false;
            IsFollowing = false;
        }

        if (!IsSettlePending)
            return ConsoleOutputSettleAction.None;

        if (!IsFollowing)
        {
            EndSettle();
            return ConsoleOutputSettleAction.Cancelled;
        }

        if (_passes >= MaxSettlePasses)
        {
            EndSettle();
            return ConsoleOutputSettleAction.GaveUp;
        }

        _passes++;

        if (_userScrollPending)
        {
            if (++_userWaitPasses <= MaxUserInputWaitPasses)
                return ConsoleOutputSettleAction.Wait;

            // No view change followed the input (for example a tap or a wheel at the end), so it was not a scroll.
            _userScrollPending = false;
        }

        if (IsAtBottom(verticalOffset, scrollableHeight))
        {
            if (++_bottomPasses >= RequiredBottomPasses)
            {
                EndSettle();
                return ConsoleOutputSettleAction.Settled;
            }

            return ConsoleOutputSettleAction.Wait;
        }

        _bottomPasses = 0;
        if (_lastEntryRevealed)
            return ConsoleOutputSettleAction.ScrollToBottom;

        _lastEntryRevealed = true;
        return ConsoleOutputSettleAction.RevealLastEntry;
    }

    private void RecordTopEntryIndex(int topEntryIndex, bool canMoveEarlier)
    {
        if (topEntryIndex < 0)
            return;

        _lastTopEntryIndex = canMoveEarlier || _lastTopEntryIndex < 0
            ? topEntryIndex
            : Math.Max(_lastTopEntryIndex, topEntryIndex);
    }

    private bool BeginSettle()
    {
        IsSettlePending = true;
        _lastEntryRevealed = false;
        _passes = 0;
        _bottomPasses = 0;
        return true;
    }

    private void EndSettle()
    {
        IsSettlePending = false;
        _entriesChangePending = false;
        _followScrollPending = false;
        _passes = 0;
        _bottomPasses = 0;
    }
}
