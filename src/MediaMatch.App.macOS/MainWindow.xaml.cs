using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MediaMatch.App.macOS.Pages;
using MediaMatch.App.macOS.Services;
using MediaMatch.Commands;
using Windows.System;

namespace MediaMatch.App.macOS;

/// <summary>
/// Main window with NavigationView shell for the macOS app.
/// No Mica backdrop or title bar customization — uses platform-native chrome.
/// </summary>
public sealed partial class MainWindow : Window
{
    private bool _isProgrammaticSelection;
    private DependencyObject? _consoleReturnFocus;

    public MainWindow()
    {
        InitializeComponent();
        Title = "MediaMatch";
        if (Content is UIElement contentElement)
        {
            var consoleAccelerator = new KeyboardAccelerator
            {
                Key = VirtualKey.C,
                Modifiers = VirtualKeyModifiers.Windows | VirtualKeyModifiers.Shift
            };
            consoleAccelerator.Invoked += ConsoleAccelerator_Invoked;
            contentElement.KeyboardAccelerators.Add(consoleAccelerator);
        }
        Closed += (_, _) => ConsolePane.ViewModel.Dispose();
        ConfigureConsole();

        NavigateToHome();
    }

    /// <summary>
    /// Navigates to the Home page on launch or by request.
    /// </summary>
    public void NavigateToHome()
    {
        SetSelectedItem(HomeNavigationItem);
        ContentFrame.Navigate(typeof(HomePage));
    }

    /// <summary>
    /// Navigates to the Settings page (used on first-run).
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

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (ReferenceEquals(args.InvokedItemContainer, ConsoleNavigationItem))
            ToggleConsoleVisibility();
    }

    private void ConsoleAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        ToggleConsoleVisibility();
        args.Handled = true;
    }

    private void ToggleConsoleVisibility()
    {
        if (ConsolePane.Visibility == Visibility.Collapsed)
        {
            if (Content is FrameworkElement { XamlRoot: { } xamlRoot })
                _consoleReturnFocus =
                    FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
            ConsolePane.Visibility = Visibility.Visible;
            ConsolePane.ViewModel.IsExpanded = true;
            DispatcherQueue.TryEnqueue(ConsolePane.FocusInput);
            return;
        }

        ConsolePane.Visibility = Visibility.Collapsed;
        if (_consoleReturnFocus is Control control)
            control.Focus(FocusState.Programmatic);
    }

    private void ConfigureConsole()
    {
        var workingDirectory = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(workingDirectory))
            workingDirectory = AppContext.BaseDirectory;

        var interaction = new NativeConsoleInteraction(
            DispatcherQueue,
            () => ConsolePane.XamlRoot);
        ConsolePane.SetExecutor(new ConsoleCommandExecutorAdapter(
            App.GetService<MediaMatchCommandLine>(),
            interaction,
            workingDirectory));
    }
}
