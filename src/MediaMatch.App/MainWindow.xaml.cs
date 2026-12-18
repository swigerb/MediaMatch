using System.Runtime.InteropServices;
using MediaMatch.App.Controls;
using MediaMatch.App.Dialogs;
using MediaMatch.App.Pages;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Commands;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.System;
using Windows.UI.Core;

namespace MediaMatch.App;

public sealed partial class MainWindow : Window
{
    private const double MinimumWidthInEffectivePixels = 520;
    private const double MinimumHeightInEffectivePixels = 640;
    private const double MinimumConsoleHeight =
        ConsolePaneLayoutPolicy.MinimumConsoleHeight;
    private const double MaximumConsoleHeight =
        ConsolePaneLayoutPolicy.MaximumConsoleHeight;
    private const double DefaultConsoleHeight = 240;

    private readonly DispatcherTimer _splashTimer;
    private FrameworkElement? _windowContent;
    private DependencyObject? _consoleReturnFocus;
    private XamlRoot? _observedXamlRoot;
    private bool _isProgrammaticSelection;
    private double _consoleHeight = DefaultConsoleHeight;
    private double _consoleRestoreHeight = DefaultConsoleHeight;
    private bool _isConsoleHeightExpanded;

    public MainWindow()
    {
        InitializeComponent();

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
            contentElement.PreviewKeyDown += Shell_PreviewKeyDown;
            AddShellAccelerator(
                contentElement,
                (VirtualKey)188,
                VirtualKeyModifiers.Control);
            AddShellAccelerator(
                contentElement,
                VirtualKey.F1,
                VirtualKeyModifiers.None);
        }
        ConsolePane.ToggleRequested += (_, _) => ToggleConsoleVisibility();
        ConsolePane.ExpandRequested += (_, _) => ToggleConsoleHeight();
        NavView.Loaded += (_, _) =>
        {
            if (NavView.SettingsItem is DependencyObject settingsItem)
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(
                    settingsItem,
                    "MainNavigationSettings");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(
                    settingsItem,
                    "Control+,");
            }
        };

        var versionString = AppVersionFormatter.GetDisplayVersion(
            System.Reflection.Assembly.GetExecutingAssembly());
        VersionText.Text = versionString;
        SplashVersionText.Text = versionString;

        // Wire navigation service to the frame
        var navigationService = App.GetService<NavigationService>();
        navigationService.SetFrame(NavFrame, SelectNavigationItem);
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

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        ApplyMinimumWindowSize();
        if (ConsolePane.Visibility == Visibility.Visible)
            SetConsoleHeight(
                _isConsoleHeightExpanded ? AvailableConsoleHeight : _consoleHeight,
                _isConsoleHeightExpanded);
    }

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

    private void CommandConsoleButton_Click(object sender, RoutedEventArgs e) =>
        ToggleConsoleVisibility();

    public bool IsCommandConsoleOpen => ConsolePane.Visibility == Visibility.Visible;

    internal static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private async void Shell_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (KeyboardShortcutPolicy.IsConsoleToggleChord(
                args.Key == VirtualKey.C,
                IsKeyDown(VirtualKey.Control),
                IsKeyDown(VirtualKey.Shift),
                IsKeyDown(VirtualKey.Menu)) &&
            KeyboardShortcutPolicy.CanToggleConsole(HasOpenModalDialog()))
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown)
                ToggleConsoleVisibility();
            return;
        }

        // A focused button consumes Enter before page accelerators, even with Ctrl held.
        if (args.Key != VirtualKey.Enter || !IsKeyDown(VirtualKey.Control) ||
            IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Menu))
            return;

        if (HasOpenModalDialog())
            return;
        if (IsCommandConsoleOpen)
        {
            args.Handled = true;
            return;
        }
        if (NavFrame.Content is not HomePage home || IsTextEntryFocused())
            return;

        args.Handled = true;
        if (!args.KeyStatus.WasKeyDown)
            await home.ApplyReviewedShortcutAsync();
    }

    public bool HasOpenModalDialog()
    {
        if (Content is not FrameworkElement { XamlRoot: { } root })
            return false;

        return VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Any(popup => popup.Child is ContentDialog);
    }

    private void AddShellAccelerator(
        UIElement content,
        VirtualKey key,
        VirtualKeyModifiers modifiers)
    {
        var accelerator = new KeyboardAccelerator
        {
            Key = key,
            Modifiers = modifiers
        };
        accelerator.Invoked += ShellAccelerator_Invoked;
        content.KeyboardAccelerators.Add(accelerator);
    }

    private async void ShellAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        var hasOpenDialog = HasOpenModalDialog();
        var hasTextEntryFocus = IsTextEntryFocused();

        if (!KeyboardShortcutPolicy.CanRunShellCommand(
                hasTextEntryFocus,
                IsCommandConsoleOpen,
                hasOpenDialog))
        {
            return;
        }

        if (sender.Key == (VirtualKey)188 &&
            sender.Modifiers == VirtualKeyModifiers.Control)
        {
            NavigateToSettings();
            args.Handled = true;
            return;
        }

        if (sender.Key == VirtualKey.F1 &&
            sender.Modifiers == VirtualKeyModifiers.None)
        {
            args.Handled = true;
            try
            {
                await App.GetService<IDialogService>()
                    .ShowAsync(new KeyboardShortcutsDialog());
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Unable to show the keyboard shortcuts dialog");
            }
        }
    }

    private bool IsTextEntryFocused()
    {
        if (Content is not FrameworkElement { XamlRoot: { } root } ||
            FocusManager.GetFocusedElement(root) is not DependencyObject focused)
        {
            return false;
        }

        for (var element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox)
                return true;
        }

        return false;
    }

    private void ToggleConsoleVisibility()
    {
        if (ConsolePane.Visibility == Visibility.Collapsed)
        {
            if (Content is FrameworkElement { XamlRoot: { } xamlRoot })
                _consoleReturnFocus =
                    FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
            ConsoleContentRow.MinHeight = MinimumConsoleHeight;
            SetConsoleHeight(
                _isConsoleHeightExpanded ? AvailableConsoleHeight : _consoleHeight,
                _isConsoleHeightExpanded);
            ConsoleSplitter.Visibility = Visibility.Visible;
            ConsolePane.Visibility = Visibility.Visible;
            ConsolePane.ViewModel.IsExpanded = true;
            DispatcherQueue.TryEnqueue(ConsolePane.FocusInput);
            return;
        }

        if (ConsoleContentRow.ActualHeight > 0)
            _consoleHeight = ConsoleContentRow.ActualHeight;
        ConsolePane.Visibility = Visibility.Collapsed;
        ConsoleSplitter.Visibility = Visibility.Collapsed;
        ConsoleContentRow.MinHeight = 0;
        ConsoleContentRow.MaxHeight = 0;
        ConsoleContentRow.Height = new GridLength(0);
        if (_consoleReturnFocus is Control control)
            control.Focus(FocusState.Programmatic);
    }

    // A fixed-height console can make the grid's desired size exceed the window on restore.
    private double AvailableConsoleHeight =>
        ConsolePaneLayoutPolicy.AvailableConsoleHeight(
            ConsoleLayoutGrid.XamlRoot.Size.Height,
            TitleRow.Height.Value,
            FooterRow.Height.Value,
            ConsoleSplitter.Height);

    private void ConsoleSplitter_ResizeRequested(
        object sender,
        GridSplitterResizeEventArgs e)
    {
        if (ConsolePane.Visibility != Visibility.Visible)
            return;

        var maximum = AvailableConsoleHeight;
        var requested = e.Target switch
        {
            GridSplitterResizeTarget.Minimum => MinimumConsoleHeight,
            GridSplitterResizeTarget.Maximum => maximum,
            _ => ConsoleContentRow.ActualHeight + e.HeightDelta
        };
        SetConsoleHeight(
            requested,
            e.Target == GridSplitterResizeTarget.Maximum);
    }

    private void ToggleConsoleHeight()
    {
        if (ConsolePane.Visibility != Visibility.Visible)
            return;

        if (_isConsoleHeightExpanded)
        {
            SetConsoleHeight(_consoleRestoreHeight);
            return;
        }

        _consoleRestoreHeight = ConsoleContentRow.ActualHeight;
        SetConsoleHeight(AvailableConsoleHeight, isExpanded: true);
    }

    private void SetConsoleHeight(double height, bool isExpanded = false)
    {
        var available = AvailableConsoleHeight;
        _consoleHeight = ConsolePaneLayoutPolicy.ClampConsoleHeight(height, available);
        _isConsoleHeightExpanded = isExpanded && _consoleHeight >= available;
        ConsoleContentRow.MaxHeight = available;
        ConsoleContentRow.Height = new GridLength(_consoleHeight);
        ConsolePane.SetHeightExpansionState(_isConsoleHeightExpanded);
    }

    private void ConfigureConsole()
    {
        var workingDirectory = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(workingDirectory))
            workingDirectory = AppContext.BaseDirectory;

        var interaction = new NativeConsoleInteraction(
            DispatcherQueue,
            App.GetService<IDialogService>());
        ConsolePane.SetExecutor(new ConsoleCommandExecutorAdapter(
            App.GetService<MediaMatchCommandLine>(),
            interaction,
            workingDirectory));
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isProgrammaticSelection)
            return;

        try
        {
            if (args.IsSettingsSelected)
            {
                NavigateToPage(typeof(SettingsPage));
            }
            else if (args.SelectedItem is NavigationViewItem item)
            {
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

    private void SelectNavigationItem(string pageKey)
    {
        object? item = pageKey switch
        {
            "home" => HomeNavigationItem,
            "settings" => NavView.SettingsItem,
            _ => NavView.MenuItems
                .OfType<NavigationViewItem>()
                .FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.Tag?.ToString(),
                        pageKey,
                        StringComparison.OrdinalIgnoreCase))
        };

        if (item is not null)
            SetSelectedItem(item);
    }

    private async void LogViewer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await App.GetService<IDialogService>()
                .ShowAsync(new LogViewerDialog());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to open log viewer");
        }
    }
}
