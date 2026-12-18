#if MEDIAMATCH_UNO_LINUX
namespace MediaMatch.App.Linux.ViewModels;
#elif MEDIAMATCH_UNO_MACOS
namespace MediaMatch.App.macOS.ViewModels;
#else
namespace MediaMatch.App.ViewModels;
#endif

public static class ConsolePaneLayoutPolicy
{
    public const double WideEntryMinWidth = 700;
    public const double MinimumConsoleHeight = 220;
    public const double MaximumConsoleHeight = 520;
    public const double MinimumWorkspaceHeight = 300;

    public static string EntryLayoutState(double paneWidth) =>
        paneWidth < WideEntryMinWidth
            ? "NarrowEntryLayout"
            : "WideEntryLayout";

    public static double AvailableConsoleHeight(
        double viewportHeight,
        double titleHeight,
        double footerHeight,
        double splitterHeight)
    {
        var available = viewportHeight - titleHeight - footerHeight
            - MinimumWorkspaceHeight - splitterHeight;
        return Math.Clamp(available, 0, MaximumConsoleHeight);
    }

    public static double ClampConsoleHeight(double requestedHeight, double availableHeight)
    {
        var maximum = Math.Clamp(availableHeight, 0, MaximumConsoleHeight);
        var minimum = Math.Min(MinimumConsoleHeight, maximum);
        return Math.Clamp(requestedHeight, minimum, maximum);
    }
}

public static class ConsoleInteractionPresentation
{
    public static string ConfirmationTitle(string prompt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        if (prompt.StartsWith(
                "Remove the local IMDb index?",
                StringComparison.OrdinalIgnoreCase))
        {
            return "Confirm local IMDb index removal";
        }

        return prompt.Contains("reviewed plan", StringComparison.OrdinalIgnoreCase)
            ? "Confirm rename plan"
            : "Confirm command action";
    }
}
