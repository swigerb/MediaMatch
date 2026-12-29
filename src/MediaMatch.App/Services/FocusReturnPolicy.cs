using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Services;

internal readonly record struct FocusReturnCandidate<T>(
    string AutomationId,
    T? Target,
    bool IsAvailable)
    where T : class;

internal sealed class ReviewShortcutOrigin(PairedReviewItemViewModel row, string? controlId)
{
    // Source GUIDs survive Match. Discovered companions are detached, cleared and
    // rebuilt with new GUIDs, so snapshot their full current path before matching.
    private readonly string _rowKey = row.Key;
    private readonly string _currentPath = row.CurrentPath;
    private PairedReviewItemViewModel _focusedRow = row;

    public bool IsReviewOnly { get; } = row.Source is null;
    public bool IsContainer => controlId is null;

    public bool MatchesControl(string id) => id.Length != 0 && id == controlId;

    public PairedReviewItemViewModel? ResolveRow(IEnumerable<PairedReviewItemViewModel> rows) =>
        IsReviewOnly
            ? FindByCurrentPath(rows.Where(candidate => candidate.Source is null), _currentPath)
            : rows.FirstOrDefault(candidate => candidate.Source is not null && candidate.Key == _rowKey);

    public static PairedReviewItemViewModel? FindByCurrentPath(
        IEnumerable<PairedReviewItemViewModel> rows,
        string path)
    {
        if (!Path.IsPathFullyQualified(path))
            return null;

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        PairedReviewItemViewModel? match = null;
        foreach (var candidate in rows)
        {
            if (!string.Equals(candidate.CurrentPath, path, comparison))
                continue;
            if (match is not null)
                return null;
            match = candidate;
        }

        return match;
    }

    // Removing several companions can move focus through successive surviving containers.
    // A move away from a row that is still present is not removal displacement.
    public bool TryFollowRemoval(
        ICollection<PairedReviewItemViewModel> rows,
        PairedReviewItemViewModel next)
    {
        if (rows.Contains(_focusedRow) || !rows.Contains(next))
            return false;

        _focusedRow = next;
        return true;
    }
}

internal sealed class FocusReturnPolicy
{
    public const string NavigationBackAutomationId = "PART_BackButton";
    public const string NavigationPaneToggleAutomationId = "PART_PaneToggleButton";
    private bool _hasUserMovedOn;

    // Each invocation gets a fresh policy. Input in a later dialog must not
    // erase a move made in the window before that dialog appeared.
    public void ObserveInput(bool isDialogInput) => _hasUserMovedOn |= !isDialogInput;

    public bool ShouldFocusHandoff(
        object? initialFocus,
        object? currentFocus,
        bool isConsoleOpen,
        bool hasOpenDialog) =>
        !_hasUserMovedOn && !isConsoleOpen && !hasOpenDialog &&
        ReferenceEquals(initialFocus, currentFocus);

    // Mirrors the UIA AutomationId fallback: WinUI template parts such as the
    // TitleBar's PART_BackButton only have x:Name, so the attached
    // AutomationProperties.AutomationId is empty and the peer reports Name.
    public static string ResolveFocusIdentity(
        string? automationId,
        string? name) =>
        !string.IsNullOrEmpty(automationId)
            ? automationId
            : name ?? string.Empty;

    public static string ResolveCandidateIdentity(
        string? automationId,
        string? name,
        string fallbackAutomationId)
    {
        var identity = ResolveFocusIdentity(automationId, name);
        return identity.Length == 0 ? fallbackAutomationId : identity;
    }

    // UIA Invoke and a command-bar click need not move focus to the button.
    // Only a shortcut is meant to return to the previously focused control.
    public static T ResolveInvoker<T>(T button, T? focused, bool isShortcut)
        where T : class =>
        isShortcut && focused is not null ? focused : button;

    // If Match disabled the origin, start with a cancellable editor, not a conflict decision.
    public static bool IsReviewFallback(PairedReviewItemViewModel? affectedRow, string? automationId) =>
        affectedRow is { CanResolveConflict: true }
            ? automationId is "EditConflictFileNameButton" or "ResolveConflictButton"
            : automationId is "ChooseMatchButton" or "MatchByProviderIdButton" or "SuggestMatchButton" or "PairedInclusionCheckBox";

    public static bool IsUsableFocusedElement(
        bool hasElement,
        bool isControl,
        bool isFrameworkElement,
        bool isLoaded,
        bool isEnabled,
        bool isVisible,
        bool isPageOrFrame = false) =>
        hasElement &&
        !isPageOrFrame &&
        (!isFrameworkElement ||
         (isLoaded &&
          isVisible &&
          (!isControl || isEnabled)));

    public static bool IsTitleBarNavigationPart(string? automationId) =>
        string.Equals(
            automationId,
            NavigationBackAutomationId,
            StringComparison.Ordinal) ||
        string.Equals(
            automationId,
            NavigationPaneToggleAutomationId,
            StringComparison.Ordinal);

    public bool ShouldRestore(
        bool hasFocusedElement,
        string? focusedAutomationId,
        bool focusedIsUsable,
        bool isCapturedElement,
        bool restoreCapturedElement,
        bool isCommandFallback = false) =>
        !_hasUserMovedOn &&
        (!hasFocusedElement ||
         !focusedIsUsable ||
         (isCapturedElement && restoreCapturedElement) ||
         isCommandFallback ||
         IsTitleBarNavigationPart(focusedAutomationId));

    public static T? Select<T>(
        params FocusReturnCandidate<T>[] candidates)
        where T : class =>
        OrderAvailable(candidates).FirstOrDefault();

    public static IEnumerable<T> OrderAvailable<T>(
        params FocusReturnCandidate<T>[] candidates)
        where T : class =>
        candidates
            .Where(candidate =>
                candidate.Target is not null &&
                candidate.IsAvailable &&
                !IsTitleBarNavigationPart(candidate.AutomationId))
            .Select(candidate => candidate.Target!)
            .Distinct();

    public static IEnumerable<T> OrderReviewTargets<T>(
        FocusReturnCandidate<T> invoker,
        FocusReturnCandidate<T> affectedRow,
        FocusReturnCandidate<T> match,
        FocusReturnCandidate<T> row,
        FocusReturnCandidate<T> list)
        where T : class =>
        OrderAvailable(invoker, affectedRow, match, row, list);

    public static IEnumerable<T> OrderHistoryTargets<T>(
        bool showResult,
        FocusReturnCandidate<T> resultDismiss,
        FocusReturnCandidate<T> capturedRevert,
        FocusReturnCandidate<T> session,
        FocusReturnCandidate<T> list,
        FocusReturnCandidate<T> revert,
        FocusReturnCandidate<T> search)
        where T : class =>
        OrderAvailable(
            showResult ? resultDismiss : capturedRevert,
            session,
            list,
            revert,
            search);

    public static int? SelectHistorySessionIndex(
        int previousIndex,
        int availableCount)
    {
        if (availableCount <= 0)
            return null;

        return Math.Clamp(previousIndex, 0, availableCount - 1);
    }
}
