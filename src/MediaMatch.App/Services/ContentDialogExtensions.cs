using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.UI.ViewManagement;

namespace MediaMatch.App.Services;

/// <summary>Helpers for showing app-themed modal dialogs.</summary>
public static class ContentDialogExtensions
{
    public static async Task<ContentDialogResult> ShowThemedAsync(this ContentDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        // WinUI allows one ContentDialog per XamlRoot; a second ShowAsync throws
        // "Only a single ContentDialog can be open at any time" (for example F1 pressed while another
        // dialog is open). Decline the new dialog instead of surfacing an unobserved COMException.
        if (IsAnotherDialogOpen(dialog))
        {
            Log.Warning(
                "Skipped showing {DialogType} because another ContentDialog is already open",
                dialog.GetType().Name);
            return ContentDialogResult.None;
        }

        if (!new AccessibilitySettings().HighContrast &&
            dialog.XamlRoot?.Content is FrameworkElement content)
            dialog.RequestedTheme = content.ActualTheme;

        return await dialog.ShowAsync();
    }

    private static bool IsAnotherDialogOpen(ContentDialog dialog) =>
        dialog.XamlRoot is { } root &&
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Any(popup => popup.Child is ContentDialog other && !ReferenceEquals(other, dialog));
}
