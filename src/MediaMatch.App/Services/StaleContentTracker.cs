using System.Runtime.CompilerServices;

namespace MediaMatch.App.Services;

/// <summary>
/// Remembers the theme and type scale that each cached page was last drawn with. WinUI does not fully
/// update a page that is out of the window when the theme, high contrast or Font size changes: values it
/// reads through ThemeResource, and colors that control templates set in visual states (such as InfoBar
/// backgrounds and checked boxes), keep their old values when the page is shown again.
/// </summary>
public sealed class StaleContentTracker
{
    private readonly ConditionalWeakTable<object, StrongBox<int>> _drawnAt = new();

    /// <summary>Gets the number of appearance changes so far.</summary>
    public int Generation { get; private set; }

    /// <summary>Records that the theme, high contrast or Font size changed.</summary>
    public void Invalidate() => Generation++;

    /// <summary>
    /// Gets whether content was drawn before the latest appearance change. Content seen for the first
    /// time was just created, so it is current.
    /// </summary>
    public bool IsStale(object content) =>
        _drawnAt.GetValue(content, _ => new StrongBox<int>(Generation)).Value != Generation;

    /// <summary>Records that content now shows the current appearance.</summary>
    public void MarkCurrent(object content) => _drawnAt.AddOrUpdate(content, new StrongBox<int>(Generation));
}
