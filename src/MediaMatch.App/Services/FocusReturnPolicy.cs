namespace MediaMatch.App.Services;

internal readonly record struct FocusReturnCandidate<T>(
    string AutomationId,
    T? Target,
    bool IsAvailable)
    where T : class;

internal static class FocusReturnPolicy
{
    public const string NavigationBackAutomationId = "PART_BackButton";

    public static bool ShouldRestore(
        bool hasFocusedElement,
        string? focusedAutomationId,
        bool focusedIsUsable,
        bool isCapturedElement) =>
        !hasFocusedElement ||
        !focusedIsUsable ||
        isCapturedElement ||
        string.Equals(
            focusedAutomationId,
            NavigationBackAutomationId,
            StringComparison.Ordinal);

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
                !string.Equals(
                    candidate.AutomationId,
                    NavigationBackAutomationId,
                    StringComparison.Ordinal))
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
