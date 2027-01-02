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
                UiText.Get("ReviewDialogContentUnavailable"));
        var xamlRoot = rootElement.XamlRoot
            ?? throw new InvalidOperationException(
                UiText.Get("ReviewDialogRootUnavailable"));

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

        // Dialogs open outside the window content, so their unstyled text needs the base size here,
        // and their title, which Windows gives a fixed size, needs it from the type scale.
        dialog.FontSize = TypeRamp.Sizes(TypeRampResources.Applied)["ControlContentThemeFontSize"];
        TemplateTextTypeScale.SetIsEnabled(dialog, true);

        dialog.Opened += WrapActions;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            dialog.Opened -= WrapActions;
        }
    }

    // ContentDialog lays its actions out in equal columns and clips labels that don't fit, which
    // cuts off German and French actions at 200% text size. A local template survives the style
    // that the default-button visual state applies.
    private static void WrapActions(ContentDialog dialog, ContentDialogOpenedEventArgs args)
    {
        if (!Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(
                "WrappingButtonContentTemplate", out var resource) ||
            resource is not DataTemplate template)
        {
            return;
        }

        var pending = new Queue<DependencyObject>();
        pending.Enqueue(dialog);
        while (pending.TryDequeue(out var element))
        {
            if (element is Button { Name: "PrimaryButton" or "SecondaryButton" or "CloseButton" } action)
            {
                action.ContentTemplate = template;
                continue;
            }

            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                pending.Enqueue(VisualTreeHelper.GetChild(element, index));
        }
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
