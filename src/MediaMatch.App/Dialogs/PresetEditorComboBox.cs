using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Dialogs;

public sealed partial class PresetEditorComboBox : ComboBox
{
    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        // WinUI 2.7 gives the face a Z translation. XAML unions 3-D descendants into
        // UIA bounds without the ancestor scroll clip, even when the face is offscreen.
        // Keep just that border in the scroll plane; leave the popup untouched.
        if (GetTemplateChild("Background") is Border background)
            background.Translation = background.Translation with { Z = 0 };
    }
}
