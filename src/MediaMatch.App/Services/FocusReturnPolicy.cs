namespace MediaMatch.App.Services;

internal readonly record struct FocusReturnCandidate<T>(
    string AutomationId,
    T? Target,
    bool IsAvailable)
    where T : class;

internal static class FocusReturnPolicy
{
    public const string NavigationBackAutomationId = "PART_BackButton";
    public const string NavigationPaneToggleAutomationId = "PART_PaneToggleButton";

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

    public static bool IsUsableFocusedElement(
        bool hasElement,
        bool isControl,
        bool isFrameworkElement,
        bool isLoaded,
        bool isEnabled,
        bool isVisible) =>
        hasElement &&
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

    public static bool ShouldRestore(
        bool hasFocusedElement,
        string? focusedAutomationId,
        bool focusedIsUsable,
        bool isCapturedElement,
        bool restoreCapturedElement,
        bool isCommandFallback = false,
        bool userIntervened = false) =>
        !userIntervened &&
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
        OrderAvailable((IEnumerable<FocusReturnCandidate<T>>)candidates);

    public static IEnumerable<T> OrderAvailable<T>(
        IEnumerable<FocusReturnCandidate<T>> candidates)
        where T : class =>
        candidates
            .Where(candidate =>
                candidate.Target is not null &&
                candidate.IsAvailable &&
                !IsTitleBarNavigationPart(candidate.AutomationId))
            .Select(candidate => candidate.Target!);

    public static int? SelectHistorySessionIndex(
        int previousIndex,
        int availableCount)
    {
        if (availableCount <= 0)
            return null;

        return Math.Clamp(previousIndex, 0, availableCount - 1);
    }
}
