using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MediaMatch.App.Web.Pages;

namespace MediaMatch.App.Web;

/// <summary>
/// Main window with NavigationView shell for the WebAssembly app.
/// No Mica backdrop or title bar customization — uses platform-native chrome.
/// </summary>
public sealed partial class MainWindow : Window
{
    private bool _isProgrammaticSelection;

    public MainWindow()
    {
        InitializeComponent();
        Title = "MediaMatch";

        NavigateToHome();
    }

    /// <summary>
    /// Navigates to the Home page on launch or by request.
    /// </summary>
    public void NavigateToHome(bool firstRun = false)
    {
        SetSelectedItem(HomeNavigationItem);
        if (firstRun && ContentFrame.Content is HomePage home)
        {
            home.ShowFirstRunWelcome();
            return;
        }

        ContentFrame.Navigate(typeof(HomePage));
    }

    /// <summary>
    /// Navigates to the Settings page.
    /// </summary>
    public void NavigateToSettings()
    {
        SetSelectedItem(NavView.SettingsItem);
        ContentFrame.Navigate(typeof(SettingsPage));
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isProgrammaticSelection)
            return;

        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItemContainer is NavigationViewItem item)
        {
            var tag = item.Tag?.ToString();
            switch (tag)
            {
                case "home":
                    ContentFrame.Navigate(typeof(HomePage));
                    break;
                case "history":
                    ContentFrame.Navigate(typeof(HistoryPage));
                    break;
            }
        }
    }

    private void SetSelectedItem(object item)
    {
        _isProgrammaticSelection = true;
        try
        {
            NavView.SelectedItem = item;
        }
        finally
        {
            _isProgrammaticSelection = false;
        }
    }
}
