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
/// When the pane can report the visible content position (the trim-independent index of the top entry and how
/// far that entry is scrolled above the viewport), that position decides scroll provenance. Trimming, appends and
/// virtualized extent re-estimates leave the visible content where it is, and follow scrolls move it later, so
/// content moving earlier is a manual or UIA ScrollPattern move even while a follow scroll or entry change is
/// pending, including a move within one wrapped entry. A trim leaves the reported position stale until the next
/// layout pass, so positions are ignored until then and the comparison resumes against the pre-trim position.
/// If a host temporarily stops reporting a previously known position, an upward offset change requests a
/// bounded confirmation pass rather than assuming it was reader-owned: virtualization estimates can move
/// offsets without moving content. Hosts that never report a position continue to use the pending-marker fallback.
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
    private double _lastTopEntryInset;
    private bool _trimLayoutPending;
    private bool _unknownPositionCheckPending;
    private bool _unknownPositionCheckExhausted;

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
        // A submit is stronger provenance than any pending offset or virtualized content position.
        // Rebaseline even if follow mode still appears enabled; the UIA scroll that prompted the submit
        // may not have produced a usable ViewChanged position yet.
        ForgetPosition();
        IsFollowing = true;
        _userScrollPending = false;
        _followScrollPending = false;
        _entriesChangePending = false;
        _unknownPositionCheckPending = false;
        _unknownPositionCheckExhausted = false;
        return BeginSettle();
    }

    public void OnOutputCleared()
    {
        IsFollowing = true;
        _userScrollPending = false;
        _lastObservedVerticalOffset = 0;
        _lastStableVerticalOffset = 0;
        _trimLayoutPending = false;
        ForgetPosition();
        _unknownPositionCheckPending = false;
        _unknownPositionCheckExhausted = false;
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

    /// <summary>
    /// The oldest entries were removed. The host's top-entry position stays stale until the next layout pass.
    /// </summary>
    public void OnEntriesTrimmed() => _trimLayoutPending = true;

    /// <summary>Marks a scroll initiated by the console's own follow-settle path.</summary>
    public void MarkFollowOwnedScroll()
    {
        _followScrollPending = true;
    }

    /// <summary>The console was shown or its viewport changed; re-settle when following.</summary>
    public bool RequestFollow()
    {
        if (!IsFollowing || _unknownPositionCheckExhausted)
            return false;

        if (_unknownPositionCheckPending && IsSettlePending)
            return true;

        return BeginSettle();
    }

    /// <param name="topEntryIndex">
    /// Absolute (trim-independent) index of the entry at the top of the viewport, or
    /// <see cref="UnknownTopEntryIndex"/> when the host cannot report it.
    /// </param>
    /// <param name="topEntryInset">How far (DIP) the top entry is scrolled above the top of the viewport.</param>
    public bool OnViewChanged(
        double verticalOffset,
        double scrollableHeight,
        bool isIntermediate,
        int topEntryIndex = UnknownTopEntryIndex,
        double topEntryInset = 0)
    {
        var atBottom = IsAtBottom(verticalOffset, scrollableHeight);
        var wasFollowing = IsFollowing;
        var positionKnown = topEntryIndex >= 0 && !_trimLayoutPending;
        var topMovedUp = !isIntermediate && positionKnown && MovedEarlier(topEntryIndex, topEntryInset);
        var offsetMovedUp = !isIntermediate &&
            (verticalOffset < _lastStableVerticalOffset - BottomTolerance ||
             verticalOffset < _lastObservedVerticalOffset - BottomTolerance);
        var unknownReportedPositionMovedUp =
            topEntryIndex < 0 &&
            _lastTopEntryIndex >= 0 &&
            !_trimLayoutPending &&
            offsetMovedUp;
        var movedUp = positionKnown
            ? topMovedUp
            : !_trimLayoutPending && offsetMovedUp;
        _lastObservedVerticalOffset = verticalOffset;
        if (!isIntermediate)
            _lastStableVerticalOffset = verticalOffset;
        if (positionKnown)
            RecordPosition(topEntryIndex, topEntryInset, canMoveEarlier: !isIntermediate);

        if (positionKnown)
        {
            _unknownPositionCheckPending = false;
            _unknownPositionCheckExhausted = false;
        }

        if (topMovedUp && !atBottom)
        {
            // Earlier content reached the top: this is a manual/UIA move, whatever programmatic change is pending.
            _userScrollPending = false;
            IsFollowing = false;
            EndSettle();
            return false;
        }

        if (IsFollowing &&
            unknownReportedPositionMovedUp &&
            !_followScrollPending &&
            !_userScrollPending)
        {
            // A virtualized extent re-estimate can lower the offset without moving visible content. Request
            // layout once and confirm against the known content position when it becomes available again.
            if (_unknownPositionCheckExhausted)
                return false;

            _unknownPositionCheckPending = true;
            if (IsSettlePending)
                return true;

            return BeginSettle();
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

        if (!IsFollowing || wasFollowing)
            return false;

        if (!positionKnown)
            ForgetPosition();
        return BeginSettle();
    }

    /// <param name="topEntryIndex">
    /// Absolute (trim-independent) index of the entry at the top of the viewport, or
    /// <see cref="UnknownTopEntryIndex"/> when the host cannot report it.
    /// </param>
    /// <param name="topEntryInset">How far (DIP) the top entry is scrolled above the top of the viewport.</param>
    public ConsoleOutputSettleAction OnLayoutUpdated(
        double verticalOffset,
        double scrollableHeight,
        int topEntryIndex = UnknownTopEntryIndex,
        double topEntryInset = 0)
    {
        var trimWasPending = _trimLayoutPending;
        var offsetMovedUp =
            verticalOffset < _lastStableVerticalOffset - BottomTolerance ||
            verticalOffset < _lastObservedVerticalOffset - BottomTolerance;
        _lastObservedVerticalOffset = verticalOffset;
        _lastStableVerticalOffset = verticalOffset;

        // This pass has applied any trim, so the host's position is current again.
        _trimLayoutPending = false;

        // Layout can run between an upward UIA scroll and its ViewChanged; it must not scroll the reader back.
        var topMovedUp = topEntryIndex >= 0 && MovedEarlier(topEntryIndex, topEntryInset);
        var unknownReportedPositionMovedUp =
            topEntryIndex < 0 &&
            _lastTopEntryIndex >= 0 &&
            !trimWasPending &&
            offsetMovedUp;
        if (topEntryIndex >= 0)
        {
            RecordPosition(topEntryIndex, topEntryInset, canMoveEarlier: true);
            _unknownPositionCheckPending = false;
            _unknownPositionCheckExhausted = false;
        }
        else if (unknownReportedPositionMovedUp)
        {
            _unknownPositionCheckPending = true;
        }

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
            var unknownPositionCheckExhausted = _unknownPositionCheckPending;
            EndSettle();
            _unknownPositionCheckExhausted = unknownPositionCheckExhausted;
            return ConsoleOutputSettleAction.GaveUp;
        }

        _passes++;

        if (_unknownPositionCheckPending)
        {
            if (topEntryIndex < 0 && !IsAtBottom(verticalOffset, scrollableHeight))
                return ConsoleOutputSettleAction.Wait;

            _unknownPositionCheckPending = false;
        }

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

    private bool MovedEarlier(int topEntryIndex, double topEntryInset) =>
        _lastTopEntryIndex >= 0 &&
        (topEntryIndex < _lastTopEntryIndex ||
         (topEntryIndex == _lastTopEntryIndex && topEntryInset < _lastTopEntryInset - BottomTolerance));

    private void RecordPosition(int topEntryIndex, double topEntryInset, bool canMoveEarlier)
    {
        // Intermediate events only move the record later, so a gesture's final position is compared with its start.
        if (canMoveEarlier ||
            _lastTopEntryIndex < 0 ||
            topEntryIndex > _lastTopEntryIndex ||
            (topEntryIndex == _lastTopEntryIndex && topEntryInset > _lastTopEntryInset))
        {
            _lastTopEntryIndex = topEntryIndex;
            _lastTopEntryInset = topEntryInset;
        }
    }

    private void ForgetPosition()
    {
        _lastTopEntryIndex = UnknownTopEntryIndex;
        _lastTopEntryInset = 0;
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
        _unknownPositionCheckPending = false;
        _passes = 0;
        _bottomPasses = 0;
    }
}
