using System.Runtime.InteropServices;
using MediaMatch.App.Dialogs;
using MediaMatch.App.Pages;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Commands;
using MediaMatch.Uno;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using Windows.System;

namespace MediaMatch.App;

public sealed partial class MainWindow : Window
{
    private const double MinimumWidthInEffectivePixels = 520;
    private const double MinimumHeightInEffectivePixels = 640;

    private readonly DispatcherTimer _splashTimer;
    private FrameworkElement? _windowContent;
    private DependencyObject? _consoleReturnFocus;
    private XamlRoot? _observedXamlRoot;
    private bool _isProgrammaticSelection;
    private object? _lastPageNavigationSelection;
    private readonly ConsoleNavigationActivationGate _consoleNavigationGate;

    public MainWindow()
    {
        InitializeComponent();
        _consoleNavigationGate = new(release => DispatcherQueue.TryEnqueue(() => release()));

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon("Assets/AppIcon.ico");
        ApplyMinimumWindowSize();
        if (Content is FrameworkElement windowContent)
        {
            _windowContent = windowContent;
            _windowContent.Loaded += Content_Loaded;
        }
        Closed += MainWindow_Closed;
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
        ConsolePane.ToggleRequested += (_, _) => ToggleConsoleVisibility();
        NavView.Loaded += (_, _) =>
        {
            if (NavView.SettingsItem is DependencyObject settingsItem)
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(
                    settingsItem,
                    "MainNavigationSettings");
            }
        };

        var versionString = AppVersionFormatter.GetDisplayVersion(
            System.Reflection.Assembly.GetExecutingAssembly());
        VersionText.Text = versionString;
        SplashVersionText.Text = versionString;

        // Wire navigation service to the frame
        var navigationService = App.GetService<NavigationService>();
        navigationService.SetFrame(NavFrame);
        ConfigureConsole();

        // Start splash fade-out timer
        _splashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _splashTimer.Tick += SplashTimer_Tick;
        _splashTimer.Start();
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hWnd);

    private void ApplyMinimumWindowSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
            return;

        var windowHandle = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var dpi = GetDpiForWindow(windowHandle);
        var scale = (dpi == 0 ? 96u : dpi) / 96.0;

        presenter.PreferredMinimumWidth = (int)Math.Ceiling(MinimumWidthInEffectivePixels * scale);
        presenter.PreferredMinimumHeight = (int)Math.Ceiling(MinimumHeightInEffectivePixels * scale);
    }

    private void Content_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { XamlRoot: { } xamlRoot })
            return;

        if (_observedXamlRoot != xamlRoot)
        {
            if (_observedXamlRoot is not null)
                _observedXamlRoot.Changed -= XamlRoot_Changed;

            _observedXamlRoot = xamlRoot;
            _observedXamlRoot.Changed += XamlRoot_Changed;
        }

        ApplyMinimumWindowSize();
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) =>
        ApplyMinimumWindowSize();

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        ConsolePane.ViewModel.Dispose();
        if (_windowContent is not null)
            _windowContent.Loaded -= Content_Loaded;

        if (_observedXamlRoot is not null)
            _observedXamlRoot.Changed -= XamlRoot_Changed;
    }

    private void SplashTimer_Tick(object? sender, object e)
    {
        _splashTimer.Stop();
        SplashFadeOut.Completed += (_, _) =>
        {
            SplashOverlay.Visibility = Visibility.Collapsed;
        };
        SplashFadeOut.Begin();
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void TitleBar_BackRequested(TitleBar sender, object args)
    {
        NavFrame.GoBack();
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

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isProgrammaticSelection)
            return;

        if (ReferenceEquals(args.SelectedItem, ConsoleNavigationItem))
        {
            if (_consoleNavigationGate.TryBeginActivation())
                ToggleConsoleVisibility();
            SetSelectedItem(_lastPageNavigationSelection ?? HomeNavigationItem);
            return;
        }

        try
        {
            if (args.IsSettingsSelected)
            {
                _lastPageNavigationSelection = sender.SettingsItem;
                NavigateToPage(typeof(SettingsPage));
            }
            else if (args.SelectedItem is NavigationViewItem item)
            {
                _lastPageNavigationSelection = item;
                switch (item.Tag)
                {
                    case "home":
                        NavigateToPage(typeof(HomePage));
                        break;
                    case "history":
                        NavigateToPage(typeof(HistoryPage));
                        break;
                    case "about":
                        NavigateToPage(typeof(AboutPage));
                        break;
                    default:
                        Log.Warning("Unknown navigation item tag: {Tag}", item.Tag);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Navigation failed");
        }
    }

    /// <summary>
    /// Programmatically navigates to the Home page.
    /// </summary>
    public void NavigateToHome()
    {
        SetSelectedItem(HomeNavigationItem);
        NavFrame.Navigate(typeof(HomePage));
    }

    /// <summary>
    /// Programmatically navigates to the Settings page.
    /// </summary>
    public void NavigateToSettings(bool firstRun = false)
    {
        if (NavView.SettingsItem is { } settingsItem)
            SetSelectedItem(settingsItem);

        NavFrame.Navigate(typeof(SettingsPage), firstRun ? "first-run" : null);
    }

    // NavigationView re-selects the current page while undoing a suppressed console selection;
    // re-navigating would rebuild the visible page.
    private void NavigateToPage(Type pageType)
    {
        if (NavFrame.CurrentSourcePageType != pageType)
            NavFrame.Navigate(pageType);
    }

    private void SetSelectedItem(object item)
    {
        if (!ReferenceEquals(item, ConsoleNavigationItem))
            _lastPageNavigationSelection = item;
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

    private async void LogViewer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new LogViewerDialog { XamlRoot = Content.XamlRoot };
            await dialog.ShowThemedAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to open log viewer");
        }
    }
}
