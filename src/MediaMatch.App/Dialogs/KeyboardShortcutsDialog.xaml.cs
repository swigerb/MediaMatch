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
}
