namespace MediaMatch.App.Services;

internal readonly record struct HomeShellStatusPresentation(string Message, string Metrics);

/// <summary>Chooses readable status text without shortening the accessible full values.</summary>
internal static class HomeShellStatusLayoutPolicy
{
    public const double FullStatusMinimumWidth = 900;

    public static HomeShellStatusPresentation GetPresentation(
        double availableWidth,
        string message,
        string metrics,
        string compactMetrics)
    {
        if (!double.IsFinite(availableWidth) || availableWidth >= FullStatusMinimumWidth)
            return new(message, metrics);

        return IsEmptyStateMessage(message)
            ? new(string.Empty, compactMetrics)
            : new(message, string.Empty);
    }

    private static bool IsEmptyStateMessage(string message) =>
        string.Equals(
            message,
            "No files loaded. Add files to begin.",
            StringComparison.Ordinal);
}
