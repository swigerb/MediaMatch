using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace MediaMatch.App.Dialogs;

public sealed partial class PresetEditorComboBox : ComboBox
{
    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        // WinUI 2.7 gives the face a Z translation. XAML unions 3-D descendants into
        // UIA bounds without the ancestor scroll clip, even when the face is offscreen.
        // Keep just that border in the scroll plane.
        if (GetTemplateChild("Background") is Border background)
            background.Translation = background.Translation with { Z = 0 };

        if (GetTemplateChild("Popup") is Popup popup)
            popup.ShouldConstrainToRootBounds = true;
    }
}
