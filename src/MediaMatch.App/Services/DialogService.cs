using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.UI.ViewManagement;

namespace MediaMatch.App.Services;

public sealed class DialogService : IDialogService
{
    private readonly Func<FrameworkElement?> _getRootElement;

    public DialogService(Func<FrameworkElement?> getRootElement)
    {
        ArgumentNullException.ThrowIfNull(getRootElement);
        _getRootElement = getRootElement;
    }

    public async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        var rootElement = _getRootElement()
            ?? throw new InvalidOperationException(
                "A dialog cannot be shown because the main window content is unavailable.");
        var xamlRoot = rootElement.XamlRoot
            ?? throw new InvalidOperationException(
                "A dialog cannot be shown because the main window XamlRoot is unavailable.");

        if (IsAnotherDialogOpen(dialog, xamlRoot))
        {
            Log.Warning(
                "Skipped showing {DialogType} because another ContentDialog is already open",
                dialog.GetType().Name);
            return ContentDialogResult.None;
        }

        SetAutomationProperties(dialog);

        dialog.XamlRoot = xamlRoot;
        if (!new AccessibilitySettings().HighContrast)
            dialog.RequestedTheme = rootElement.ActualTheme;

        return await dialog.ShowAsync();
    }

    private static void SetAutomationProperties(ContentDialog dialog)
    {
        var title = dialog.Title?.ToString();
        if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(dialog)) &&
            !string.IsNullOrWhiteSpace(title))
        {
            AutomationProperties.SetName(dialog, title);
        }

        if (string.IsNullOrWhiteSpace(AutomationProperties.GetAutomationId(dialog)))
        {
            var id = dialog is { Title: string titled } && !string.IsNullOrWhiteSpace(titled)
                ? ToIdentifier(titled) + "Dialog"
                : dialog.GetType().Name;
            AutomationProperties.SetAutomationId(dialog, id);
        }
    }

    private static string ToIdentifier(string value) =>
        new(value.Where(char.IsLetterOrDigit).ToArray());

    private static bool IsAnotherDialogOpen(ContentDialog dialog, XamlRoot root) =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Any(popup => popup.Child is ContentDialog other && !ReferenceEquals(other, dialog));
}
