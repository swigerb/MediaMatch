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

    /// <summary>Names the status bar as one sentence per part, without doubling a message's end mark.</summary>
    public static string GetAccessibleName(string panelName, string message, string metrics) =>
        string.IsNullOrWhiteSpace(message)
            ? UiText.Format("ShellPanelStatusMetricsOnly", panelName, metrics)
            : UiText.Format(
                "ShellPanelStatus",
                panelName,
                message.TrimEnd().TrimEnd('.', '。', '…'),
                metrics);
}
