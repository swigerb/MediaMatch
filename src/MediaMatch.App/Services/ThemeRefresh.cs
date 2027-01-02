using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Serilog;

namespace MediaMatch.App.Services;

/// <summary>
/// Brings screens up to date after the theme, high contrast or Font size changes. WinUI updates what is
/// in the window, but a cached page (Rename, Episodes, Subtitles and Tools share one) keeps old colors and
/// sizes, for example a dark InfoBar background under light text. Such a page is refreshed when it is shown.
/// </summary>
internal static class ThemeRefresh
{
    private static readonly StaleContentTracker Tracker = new();
    private static bool _refreshing;

    /// <summary>Records an appearance change, so cached pages refresh when they are next shown.</summary>
    public static void Invalidate() => Tracker.Invalidate();

    /// <summary>Records every change of the window's theme, including a Windows light or dark switch.</summary>
    public static void Watch(FrameworkElement root) =>
        root.ActualThemeChanged += (_, _) =>
        {
            if (!_refreshing)
                Invalidate();
        };

    /// <summary>Refreshes a page that missed an appearance change, once it is back in the window.</summary>
    public static void RefreshWhenShown(FrameworkElement? content)
    {
        if (content is null || !Tracker.IsStale(content))
            return;

        // The page must be in the window, or the refresh misses the same values again.
        if (content.IsLoaded)
            Refresh(content);
        else
            content.Loaded += RefreshOnLoaded;
    }

    /// <summary>
    /// Makes an element read its ThemeResource values and visual state colors again. WinUI does this only
    /// when the theme changes, so switch it away and back; both changes happen before the next frame.
    /// </summary>
    /// <remarks>
    /// After the Font size changes under an explicit Light theme, WinUI can fail the first switch of a large
    /// tree with E_POINTER, while the same switch of each part succeeds. So a failed element is refreshed
    /// part by part and then switched again.
    /// </remarks>
    public static void Refresh(FrameworkElement element)
    {
        _refreshing = true;
        try
        {
            Exception? error = null;
            if (RefreshInParts(element, ref error))
                Tracker.MarkCurrent(element);
            else
                Log.Warning(error, "Could not refresh {Element} after a theme or Font size change", element.GetType().Name);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private static bool RefreshInParts(FrameworkElement element, ref Exception? error)
    {
        if (TrySwitch(element, ref error))
            return true;

        Log.Debug(error, "Refreshing {Element} part by part", element.GetType().Name);
        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(element, i) is FrameworkElement child)
                RefreshInParts(child, ref error);
        }

        return TrySwitch(element, ref error);
    }

    private static bool TrySwitch(FrameworkElement element, ref Exception? error)
    {
        var requested = element.RequestedTheme;
        try
        {
            try
            {
                element.RequestedTheme = element.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            }
            finally
            {
                element.RequestedTheme = requested;
            }

            return true;
        }
        catch (Exception ex)
        {
            // Old colors or sizes until the next change are better than closing the app.
            error = ex;
            if (element.RequestedTheme != requested)
            {
                try
                {
                    element.RequestedTheme = requested;
                }
                catch (Exception restoreError)
                {
                    error = restoreError;
                }
            }

            return false;
        }
    }

    private static void RefreshOnLoaded(object sender, RoutedEventArgs args)
    {
        var content = (FrameworkElement)sender;
        content.Loaded -= RefreshOnLoaded;
        if (Tracker.IsStale(content))
            Refresh(content);
    }
}
