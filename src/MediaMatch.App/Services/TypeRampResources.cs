using System.Runtime.CompilerServices;
using MediaMatch.Core.Configuration;
using Microsoft.UI.Xaml;

namespace MediaMatch.App.Services;

/// <summary>
/// Writes the <see cref="TypeRamp"/> sizes into the application resources and the main window's root.
/// Text styles and controls read these keys through ThemeResource, so every screen, dialog and flyout
/// follows them.
/// </summary>
internal static class TypeRampResources
{
    private static readonly ConditionalWeakTable<FrameworkElement, StrongBox<int>> RefreshedVersions = new();
    private static readonly List<WeakReference<FrameworkElement>> Scopes = [];
    private static FontScale _applied = FontScale.Medium;
    private static int _version;

    /// <summary>Gets the Font size setting the resources currently hold.</summary>
    public static FontScale Applied => _applied;

    /// <summary>
    /// Applies a Font size setting. Before the main window exists this only sets the resources, so the
    /// first screen is created at the right size; afterwards the visible screen is refreshed in place.
    /// </summary>
    public static void Apply(FontScale fontScale)
    {
        if (fontScale == _applied)
            return;

        _applied = fontScale;
        _version++;
        ReplaceTypeScale(Microsoft.UI.Xaml.Application.Current.Resources);
        Scopes.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (var reference in Scopes)
        {
            if (reference.TryGetTarget(out var scope))
                ReplaceTypeScale(scope.Resources);
        }

        TemplateTextTypeScale.Refresh();
        if (App.MainWindow?.Content is FrameworkElement root)
            Refresh(root);
    }

    /// <summary>
    /// Gives an element its own copy of the type scale, kept up to date. Controls from other libraries,
    /// such as the Windows Community Toolkit settings cards, look up their own defaults before the
    /// application resources, but they find resources on the elements above them first. Attach the
    /// main window's root, and any element whose resources merge a library dictionary.
    /// </summary>
    public static void AttachTo(FrameworkElement scope)
    {
        ReplaceTypeScale(scope.Resources);
        Scopes.RemoveAll(reference => !reference.TryGetTarget(out _));
        Scopes.Add(new WeakReference<FrameworkElement>(scope));
    }

    // Keys loaded from XAML cannot be changed in place (WinUI fails with E_FAIL), so the whole type
    // scale dictionary is replaced. In App.xaml it is merged after the Windows resources.
    private static void ReplaceTypeScale(ResourceDictionary owner)
    {
        var scale = new ResourceDictionary();
        foreach (var (key, size) in TypeRamp.Sizes(_applied))
            scale[key] = size;

        var merged = owner.MergedDictionaries;
        var index = IndexOfTypeScale(merged);
        if (index < 0)
            merged.Add(scale);
        else
            merged[index] = scale;
    }

    /// <summary>
    /// Refreshes a cached page that was out of the visual tree when the Font size changed.
    /// </summary>
    public static void RefreshIfStale(FrameworkElement? page)
    {
        if (page is null)
            return;

        var seen = RefreshedVersions.GetValue(page, _ => new StrongBox<int>(_version));
        if (seen.Value != _version)
            Refresh(page);
    }

    private static int IndexOfTypeScale(IList<ResourceDictionary> merged)
    {
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            if (merged[i].ContainsKey(TypeRamp.MarkerKey))
                return i;
        }

        return -1;
    }

    // WinUI reads ThemeResource values again only when the theme changes, so switch it away and back.
    // Both changes happen before the next frame is drawn, so the screen does not flash.
    private static void Refresh(FrameworkElement element)
    {
        var requested = element.RequestedTheme;
        element.RequestedTheme = element.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        element.RequestedTheme = requested;
        RefreshedVersions.AddOrUpdate(element, new StrongBox<int>(_version));
    }
}
