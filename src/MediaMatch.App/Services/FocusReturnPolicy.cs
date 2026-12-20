namespace MediaMatch.App.Services;

internal readonly record struct FocusReturnCandidate<T>(
    string AutomationId,
    T? Target,
    bool IsAvailable)
    where T : class;

internal sealed class FocusReturnPolicy
{
    public const string NavigationBackAutomationId = "PART_BackButton";
    public const string NavigationPaneToggleAutomationId = "PART_PaneToggleButton";
    public const string HistoryResultAutomationId = "HistoryRevertResultToggle";
    private bool _hasUserMovedOn;

    // Each invocation gets a fresh policy. Input in a later dialog must not
    // erase a move made in the window before that dialog appeared.
    public void ObserveInput(bool isDialogInput) => _hasUserMovedOn |= !isDialogInput;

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
         (!restoreCapturedElement && focusedAutomationId is HistoryResultAutomationId or "ExpanderHeader") ||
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
        FocusReturnCandidate<T> resultHeader,
        FocusReturnCandidate<T> capturedRevert,
        FocusReturnCandidate<T> session,
        FocusReturnCandidate<T> list,
        FocusReturnCandidate<T> revert,
        FocusReturnCandidate<T> search)
        where T : class =>
        OrderAvailable(
            showResult ? resultHeader : capturedRevert,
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
