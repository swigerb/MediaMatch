using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;

namespace MediaMatch.App.Services;

/// <summary>Helpers for showing app-themed modal dialogs.</summary>
public static class ContentDialogExtensions
{
    public static async Task<ContentDialogResult> ShowThemedAsync(this ContentDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        if (!new AccessibilitySettings().HighContrast &&
            dialog.XamlRoot?.Content is FrameworkElement content)
            dialog.RequestedTheme = content.ActualTheme;

        return await dialog.ShowAsync();
    }
}
