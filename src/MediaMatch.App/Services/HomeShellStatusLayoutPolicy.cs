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
        string compactMetrics,
        bool hasLoadedItems,
        bool isError)
    {
        if (!double.IsFinite(availableWidth) || availableWidth >= FullStatusMinimumWidth)
            return new(message, metrics);

        if (isError)
            return new(message, string.Empty);

        return hasLoadedItems
            ? new(message, compactMetrics)
            : new(string.Empty, compactMetrics);
    }
}
