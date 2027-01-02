using MediaMatch.Core.Configuration;
using Microsoft.UI.Xaml;

namespace MediaMatch.App.Services;

/// <summary>
/// Keeps the <see cref="TypeRamp"/> sizes in the application resources. Text styles and controls read these
/// keys through ThemeResource, so every screen, dialog and flyout follows the Font size setting.
/// </summary>
/// <remarks>
/// While the window is open, change sizes only in the application resources. Changing the resources of an
/// element that is in the window, even adding a dictionary to them, makes WinUI take theme colors from the
/// Windows theme instead of the app's Light or Dark setting at the next theme change, and on the window root
/// that change fails with E_POINTER. The app's dictionary is created in code because WinUI cannot change keys
/// loaded from XAML (E_FAIL).
/// </remarks>
internal static class TypeRampResources
{
    private static ResourceDictionary? _appScale;
    private static FontScale _applied = FontScale.Medium;
    private static bool _refreshPending;

    /// <summary>Gets the Font size setting the resources currently hold.</summary>
    public static FontScale Applied => _applied;

    /// <summary>
    /// Applies a Font size setting. Call it at startup before the main window exists, so the first screen
    /// is created at the saved size; afterwards it refreshes the window in place.
    /// </summary>
    public static void Apply(FontScale fontScale)
    {
        if (_appScale is not null && fontScale == _applied)
            return;

        _applied = fontScale;
        if (_appScale is null)
        {
            // Merged after the App.xaml sizes, so these win.
            _appScale = CreateScale();
            Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries.Add(_appScale);
        }
        else
        {
            TypeRamp.Write(_appScale, _applied);
        }

        if (App.MainWindow?.Content is not FrameworkElement root)
            return;

        ThemeRefresh.Invalidate();
        if (_refreshPending)
            return;

        // Once the control that changed the setting is done; several quick changes refresh once.
        _refreshPending = true;
        root.DispatcherQueue.TryEnqueue(() =>
        {
            _refreshPending = false;
            TemplateTextTypeScale.Refresh(root);
            ThemeRefresh.Refresh(root);
        });
    }

    /// <summary>
    /// Gives a page or panel the sizes that library controls also define themselves (<see cref="TypeRamp.LibraryKeys"/>),
    /// such as the description size of the Windows Community Toolkit settings cards. Those controls find
    /// their own defaults before the application resources, but they find resources on the elements above
    /// them first. Attach each page that shows such controls, and any panel whose resources merge a library
    /// dictionary, from the page's constructor. The copy is never changed afterwards (see the remarks on
    /// this class); <see cref="TemplateTextTypeScale"/> resizes the cards of a page that stays on screen
    /// through a change.
    /// </summary>
    public static void AttachTo(FrameworkElement scope)
    {
        if (scope.IsLoaded)
            throw new InvalidOperationException("Attach the type scale before the element is shown.");

        var sizes = TypeRamp.Sizes(_applied);
        var libraryScale = new ResourceDictionary();
        foreach (var key in TypeRamp.LibraryKeys)
            libraryScale[key] = sizes[key];

        scope.Resources.MergedDictionaries.Add(libraryScale);
    }

    private static ResourceDictionary CreateScale()
    {
        var scale = new ResourceDictionary();
        TypeRamp.Write(scale, _applied);
        return scale;
    }
}