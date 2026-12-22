using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MediaMatch.App.Linux.Pages;
using MediaMatch.App.Linux.Services;
using MediaMatch.Commands;
using MediaMatch.Uno;
using Windows.System;

namespace MediaMatch.App.Linux;

/// <summary>
/// Main window with NavigationView shell for the Linux app.
/// No Mica backdrop or title bar customization — uses platform-native chrome.
/// </summary>
public sealed partial class MainWindow : Window
{
    private bool _isProgrammaticSelection;
    private DependencyObject? _consoleReturnFocus;
    private readonly ConsoleNavigationActivationGate _consoleNavigationGate;

    public MainWindow()
    {
        InitializeComponent();
        _consoleNavigationGate = new(release => DispatcherQueue.TryEnqueue(() => release()));
        Title = "MediaMatch";
        if (Content is UIElement contentElement)
        {
            var consoleAccelerator = new KeyboardAccelerator
            {
                Key = VirtualKey.C,
                Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift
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
            NavigateToPage(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItemContainer is NavigationViewItem item)
        {
            var tag = item.Tag?.ToString();
            switch (tag)
            {
                case "home":
                    NavigateToPage(typeof(HomePage));
                    break;
                case "history":
                    NavigateToPage(typeof(HistoryPage));
                    break;
            }
        }
    }

    // NavigationView re-selects the current page while undoing a suppressed console selection;
    // re-navigating would rebuild the visible page.
    private void NavigateToPage(Type pageType)
    {
        if (ContentFrame.CurrentSourcePageType != pageType)
            ContentFrame.Navigate(pageType);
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
        if (ReferenceEquals(args.InvokedItemContainer, ConsoleNavigationItem)
            && _consoleNavigationGate.TryBeginActivation())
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
