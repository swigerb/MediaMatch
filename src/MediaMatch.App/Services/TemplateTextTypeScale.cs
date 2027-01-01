using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MediaMatch.App.Services;

/// <summary>
/// Makes text inside some Windows control templates follow the Font size setting. The AppBarButton,
/// AppBarToggleButton and ContentDialog templates give their labels and titles a fixed size, and the
/// InfoBar template reads its title and message sizes only once. App.xaml and DialogService turn this
/// on for those controls, and their text then gets its size from the type scale whenever it changes.
/// </summary>
public static class TemplateTextTypeScale
{
    private static readonly (string Part, string Key)[] CommandButtonParts =
    [
        ("TextLabel", TypeRamp.CommandLabelKey),
        ("OverflowTextLabel", TypeRamp.CommandOverflowLabelKey),
    ];

    private static readonly (string Part, string Key)[] InfoBarParts =
    [
        ("Title", "InfoBarTitleFontSize"),
        ("Message", "InfoBarMessageFontSize"),
    ];

    private static readonly (string Part, string Key)[] DialogParts =
    [
        ("Title", "SubtitleTextBlockFontSize"),
    ];

    private static readonly List<WeakReference<Control>> Controls = [];

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(TemplateTextTypeScale),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Resizes the template text of every control that has been shown.</summary>
    internal static void Refresh()
    {
        Controls.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (var reference in Controls)
        {
            if (reference.TryGetTarget(out var control))
                ApplySizes(control);
        }
    }

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Control control)
            return;

        control.Loaded -= Control_Loaded;
        if (args.NewValue is true)
            control.Loaded += Control_Loaded;
    }

    private static void Control_Loaded(object sender, RoutedEventArgs args)
    {
        var control = (Control)sender;
        if (!Controls.Exists(reference => reference.TryGetTarget(out var tracked) && ReferenceEquals(tracked, control)))
            Controls.Add(new WeakReference<Control>(control));

        ApplySizes(control);
    }

    private static void ApplySizes(Control control)
    {
        var sizes = TypeRamp.Sizes(TypeRampResources.Applied);
        var parts = control switch
        {
            InfoBar => InfoBarParts,
            ContentDialog => DialogParts,
            _ => CommandButtonParts,
        };
        foreach (var (part, key) in parts)
        {
            switch (FindTemplatePart(control, part))
            {
                case TextBlock text:
                    text.FontSize = sizes[key];
                    break;
                case Control partControl:
                    partControl.FontSize = sizes[key];
                    break;
            }
        }
    }

    private static FrameworkElement? FindTemplatePart(DependencyObject parent, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(parent, i) is not FrameworkElement child)
                continue;
            if (child.Name == name)
                return child;
            if (FindTemplatePart(child, name) is { } match)
                return match;
        }

        return null;
    }
}
