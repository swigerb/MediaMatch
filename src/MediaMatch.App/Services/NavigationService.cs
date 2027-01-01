using MediaMatch.App.Pages;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Services;

/// <summary>
/// Concrete navigation service backed by a WinUI Frame.
/// </summary>
public sealed class NavigationService : INavigationService
{
    private Frame? _frame;
    private Action<string, string?>? _onNavigated;

    private static readonly Dictionary<string, Type> PageMap = new()
    {
        ["home"] = typeof(HomePage),
        ["history"] = typeof(HistoryPage),
        ["help"] = typeof(HelpPage),
        ["settings"] = typeof(SettingsPage),
        ["about"] = typeof(AboutPage),
    };

    public void SetFrame(Frame frame, Action<string, string?>? onNavigated = null)
    {
        _frame = frame;
        _onNavigated = onNavigated;
    }

    public bool CanGoBack => _frame?.CanGoBack ?? false;

    public void NavigateTo(string pageKey, string? section = null)
    {
        if (PageMap.TryGetValue(pageKey, out var pageType))
        {
            _frame?.Navigate(pageType, section);
            _onNavigated?.Invoke(pageKey, section);
        }
    }

    public void GoBack()
    {
        if (_frame?.CanGoBack == true)
        {
            _frame.GoBack();
        }
    }
}
