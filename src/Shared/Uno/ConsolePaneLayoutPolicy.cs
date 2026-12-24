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

public sealed class ConsolePaneHeightState
{
    public ConsolePaneHeightState(double initialHeight)
    {
        PreferredHeight = ConsolePaneLayoutPolicy.ClampConsoleHeight(
            initialHeight,
            ConsolePaneLayoutPolicy.MaximumConsoleHeight);
        RestoreHeight = PreferredHeight;
        Height = PreferredHeight;
    }

    public double Height { get; private set; }

    public double PreferredHeight { get; private set; }

    public double RestoreHeight { get; private set; }

    public bool IsExpanded { get; private set; }

    public void ApplySplitterTarget(
        ConsolePaneSplitterTarget target,
        double actualHeight,
        double heightDelta,
        double availableHeight)
    {
        if (target == ConsolePaneSplitterTarget.Maximum)
        {
            Expand(availableHeight);
            return;
        }

        var requestedHeight = target == ConsolePaneSplitterTarget.Minimum
            ? ConsolePaneLayoutPolicy.MinimumConsoleHeight
            : actualHeight + heightDelta;
        Resize(requestedHeight, availableHeight);
    }

    public void Resize(double requestedHeight, double availableHeight)
    {
        PreferredHeight = ConsolePaneLayoutPolicy.ClampConsoleHeight(
            requestedHeight,
            ConsolePaneLayoutPolicy.MaximumConsoleHeight);
        Height = ConsolePaneLayoutPolicy.ClampConsoleHeight(
            PreferredHeight,
            availableHeight);
        IsExpanded = false;
    }

    public void Expand(double availableHeight)
    {
        if (!IsExpanded)
            RestoreHeight = PreferredHeight;

        Height = ConsolePaneLayoutPolicy.ClampConsoleHeight(
            availableHeight,
            availableHeight);
        IsExpanded = true;
    }

    public void ToggleExpanded(double availableHeight)
    {
        if (!IsExpanded)
        {
            Expand(availableHeight);
            return;
        }

        PreferredHeight = RestoreHeight;
        Height = ConsolePaneLayoutPolicy.ClampConsoleHeight(
            PreferredHeight,
            availableHeight);
        IsExpanded = false;
    }

    public void Reflow(double availableHeight)
    {
        Height = ConsolePaneLayoutPolicy.ClampConsoleHeight(
            IsExpanded ? availableHeight : PreferredHeight,
            availableHeight);
    }
}

public enum ConsolePaneSplitterTarget
{
    Relative,
    Minimum,
    Maximum
}

public static class ContentDialogLayoutPolicy
{
    public const double DiagnosticsMinimumContentWidth = 320;
    public const double DiagnosticsMaximumOuterWidth = 960;
    public const double DiagnosticsHorizontalPadding = 48;
    public const double DiagnosticsHorizontalBorder = 4;
    public const double DiagnosticsViewportClearance = 24;
    public const double DiagnosticsMaximumContentWidth =
        DiagnosticsMaximumOuterWidth
        - DiagnosticsHorizontalPadding
        - DiagnosticsHorizontalBorder;

    public static double DiagnosticsContentWidth(double viewportWidth) =>
        Math.Clamp(
            viewportWidth
            - DiagnosticsViewportClearance
            - DiagnosticsHorizontalPadding
            - DiagnosticsHorizontalBorder,
            DiagnosticsMinimumContentWidth,
            DiagnosticsMaximumContentWidth);

    public static double DiagnosticsContentMaxHeight(double viewportHeight) =>
        Math.Max(360, viewportHeight - 120);

    public static double ShortcutsContentMaxHeight(double viewportHeight) =>
        Math.Max(360, viewportHeight - 160);
}

public static class ConsoleInteractionPresentation
{
    internal static string Text(string key, string english, params object?[] args)
    {
#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, english, args);
#else
        return UiText.Format(key, args);
#endif
    }

    public static string ConfirmationTitle(string prompt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        if (prompt.StartsWith(
                "Remove the local IMDb index?",
                StringComparison.OrdinalIgnoreCase))
        {
            return Text("ConsoleConfirmIndex", "Confirm local IMDb index removal");
        }

        return prompt.Contains("reviewed plan", StringComparison.OrdinalIgnoreCase)
            ? Text("ConsoleConfirmPlan", "Confirm rename plan")
            : Text("ConsoleConfirmAction", "Confirm command action");
    }
}
