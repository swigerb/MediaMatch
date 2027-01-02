using System.Runtime.CompilerServices;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MediaMatch.App.Services;

/// <summary>
/// Makes text inside some control templates follow the Font size setting. The AppBarButton,
/// AppBarToggleButton and ContentDialog templates give their labels and titles a fixed size, and the
/// InfoBar template reads its title and message sizes only once. App.xaml and DialogService turn this
/// on for those controls, and their text then gets its size from the type scale whenever it changes.
/// Windows Community Toolkit settings cards take their description size from the type scale copy their
/// page was created with; this resizes the cards of a page that stays on screen through a change.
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

    private static readonly (string Part, string Key)[] SettingsCardParts =
    [
        ("PART_DescriptionPresenter", "SettingsCardDescriptionFontSize"),
    ];

    private static readonly List<WeakReference<Control>> Controls = [];
    private static readonly ConditionalWeakTable<FrameworkElement, object> WatchedCardHosts = new();

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(TemplateTextTypeScale),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>
    /// Resizes the template text of every control that has been shown, and of the settings cards in the
    /// window, including cards their expanders create later.
    /// </summary>
    internal static void Refresh(DependencyObject window)
    {
        WatchSettingsCards(window);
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

    private static void Control_Loaded(object sender, RoutedEventArgs args) => Track((Control)sender);

    private static void Track(Control control)
    {
        if (!Controls.Exists(reference => reference.TryGetTarget(out var tracked) && ReferenceEquals(tracked, control)))
            Controls.Add(new WeakReference<Control>(control));

        if (control.IsLoaded)
            ApplySizes(control);
    }

    private static void WatchSettingsCards(DependencyObject element)
    {
        switch (element)
        {
            case SettingsCard card:
                card.Loaded -= Control_Loaded;
                card.Loaded += Control_Loaded;
                Track(card);
                break;
            case ItemsRepeater repeater when WatchedCardHosts.TryAdd(repeater, repeater):
                repeater.ElementPrepared += (_, prepared) => WatchSettingsCards(prepared.Element);
                break;
            case SettingsExpander expander when WatchedCardHosts.TryAdd(expander, expander):
                // A collapsed expander may create its list only when it opens.
                expander.Expanded += (_, _) => expander.DispatcherQueue.TryEnqueue(() => WatchSettingsCards(expander));
                break;
        }

        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < count; i++)
            WatchSettingsCards(VisualTreeHelper.GetChild(element, i));
    }

    private static void ApplySizes(Control control)
    {
        var sizes = TypeRamp.Sizes(TypeRampResources.Applied);
        var parts = control switch
        {
            InfoBar => InfoBarParts,
            ContentDialog => DialogParts,
            SettingsCard => SettingsCardParts,
            _ => CommandButtonParts,
        };
        foreach (var (part, key) in parts)
        {
            switch (FindTemplatePart(control, part))
            {
                case TextBlock text:
                    text.FontSize = sizes[key];
                    break;
                case ContentPresenter presenter:
                    presenter.FontSize = sizes[key];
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
