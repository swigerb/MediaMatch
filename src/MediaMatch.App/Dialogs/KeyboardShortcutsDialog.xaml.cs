using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog displaying all available keyboard shortcuts.
/// Triggered by F1.
/// </summary>
public sealed partial class KeyboardShortcutsDialog : ContentDialog
{
    public KeyboardShortcutsDialog()
    {
        InitializeComponent();
        Opened += KeyboardShortcutsDialog_Opened;
        Closed += KeyboardShortcutsDialog_Closed;
        PreviewKeyDown += (_, args) =>
        {
            var offset = args.Key switch
            {
                VirtualKey.Home => 0,
                VirtualKey.End => ShortcutScrollViewer.ScrollableHeight,
                VirtualKey.PageDown => ShortcutScrollViewer.VerticalOffset + ShortcutScrollViewer.ViewportHeight,
                VirtualKey.PageUp => ShortcutScrollViewer.VerticalOffset - ShortcutScrollViewer.ViewportHeight,
                _ => (double?)null
            };
            if (offset is null)
                return;
            args.Handled = true;
            ShortcutScrollViewer.ChangeView(null, Math.Clamp(offset.Value, 0, ShortcutScrollViewer.ScrollableHeight), null, true);
        };
    }

    private void KeyboardShortcutsDialog_Opened(
        ContentDialog sender,
        ContentDialogOpenedEventArgs args)
    {
        UpdateResponsiveBounds();
        if (XamlRoot is not null)
            XamlRoot.Changed += XamlRoot_Changed;
    }

    private void KeyboardShortcutsDialog_Closed(
        ContentDialog sender,
        ContentDialogClosedEventArgs args)
    {
        if (XamlRoot is not null)
            XamlRoot.Changed -= XamlRoot_Changed;
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) =>
        UpdateResponsiveBounds();

    private void UpdateResponsiveBounds()
    {
        if (XamlRoot is not null)
            ShortcutScrollViewer.MaxHeight =
                ContentDialogLayoutPolicy.ShortcutsContentMaxHeight(
                    XamlRoot.Size.Height);
    }
}
