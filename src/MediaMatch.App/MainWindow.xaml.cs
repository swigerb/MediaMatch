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
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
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
    private const double DefaultConsoleHeight = 240;

    private readonly DispatcherTimer _splashTimer;
    private readonly ConsolePaneHeightState _consoleHeightState =
        new(DefaultConsoleHeight);
    private FrameworkElement? _windowContent;
    private DependencyObject? _consoleReturnFocus;
    private XamlRoot? _observedXamlRoot;
    private bool _isProgrammaticSelection;
    private string _currentHomeMode = "rename";
    private string _shellStatusMessage = string.Empty;
    private string _shellStatusMetrics = string.Empty;
    private string _shellCompactStatusMetrics = string.Empty;
    private bool _shellStatusHasLoadedItems;
    private bool _shellStatusIsError;

    /// <summary>The bar that offers new files from the watched folder.</summary>
    public WatchedFilesViewModel WatchedFiles { get; } = App.GetService<WatchedFilesViewModel>();

    /// <summary>Gets whether the user has this window in front.</summary>
    public bool IsInForeground { get; private set; }

    public string VersionLabel { get; } = AppVersionFormatter.GetFooterVersion(typeof(MainWindow).Assembly);
    public string VersionDetails { get; } = UiText.Format("ShellVersionAbout",
        AppVersionFormatter.GetFooterVersion(typeof(MainWindow).Assembly, includeBuild: true));

    public MainWindow()
    {
        InitializeComponent();
        if (Content is FrameworkElement root)
            ThemeRefresh.Watch(root);
        Activated += (_, args) => IsInForeground = args.WindowActivationState != WindowActivationState.Deactivated;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // WinUI's TitleBar throws if its template is applied while the window is minimized, because the
        // window then reports a negative width for the caption buttons. That ended the app when Windows
        // started it minimized, or when someone minimized it before the first layout. So apply it now.
        AppTitleBar.ApplyTemplate();
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon("Assets/AppIcon.ico");
        ApplyMinimumWindowSize();
        StatusBarGrid.SizeChanged += (_, _) =>
        {
            ApplyShellStatusPresentation();
            if (IsCommandConsoleOpen)
            {
                _consoleHeightState.Reflow(AvailableConsoleHeight);
                ApplyConsoleHeight();
            }
        };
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
            VirtualKey[] modeKeys =
            [
                VirtualKey.Number1,
                VirtualKey.Number2,
                VirtualKey.Number3,
                VirtualKey.Number4,
                VirtualKey.Number5,
                VirtualKey.Number6
            ];
            foreach (var key in modeKeys)
            {
                AddShellAccelerator(
                    contentElement,
                    key,
                    VirtualKeyModifiers.Control);
            }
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
        {
            _consoleHeightState.Reflow(AvailableConsoleHeight);
            ApplyConsoleHeight();
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _windowClosed = true;
        StopWalkthrough(restorePage: false);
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
            if (_offerWalkthrough)
                OfferWalkthrough();
        };
        SplashFadeOut.Begin();
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        if (!IsWalking)
            NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void TitleBar_BackRequested(TitleBar sender, object args)
    {
        if (!IsWalking && NavFrame.CanGoBack)
            NavFrame.GoBack();
    }

    private void CommandConsoleButton_Click(object sender, RoutedEventArgs e) =>
        ToggleConsoleVisibility();

    private void FooterVersion_Click(Hyperlink sender, HyperlinkClickEventArgs args) =>
        NavigateToPage(typeof(AboutPage));

    /// <summary>Opens the window out of the way, with a button on the taskbar.</summary>
    public void Minimize() => (AppWindow.Presenter as OverlappedPresenter)?.Minimize();

    /// <summary>Brings the window back from the taskbar and in front of others.</summary>
    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        AppWindow.MoveInZOrderAtTop();
    }

    public bool IsCommandRunning => ConsolePane.ViewModel.IsBusy;

    public bool IsCommandConsoleOpen => ConsolePane.Visibility == Visibility.Visible;

    internal static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private async void Shell_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (IsWalking)
        {
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                StopWalkthrough();
            }
            return;
        }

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
        if (IsWalking)
            return true;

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
            FocusShortcutDestination();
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
            return;
        }

        if (sender.Modifiers == VirtualKeyModifiers.Control &&
            (int)sender.Key >= (int)VirtualKey.Number1 &&
            (int)sender.Key <= (int)VirtualKey.Number6)
        {
            NavigateToHome(HomeModeKey((int)sender.Key - (int)VirtualKey.Number1));
            FocusShortcutDestination();
            args.Handled = true;
        }
    }

    private void FocusShortcutDestination()
    {
        // Switching modes collapses the old panel in the cached Home page. Without an
        // explicit destination WinUI can move focus outside the frame to the console.
        if (NavFrame.Content is not Page page)
            return;

        var selection = NavView.SelectedItem;
        if (page.IsLoaded)
            QueueFocus();
        else
            page.Loaded += DestinationLoaded;

        void DestinationLoaded(object sender, RoutedEventArgs args)
        {
            page.Loaded -= DestinationLoaded;
            QueueFocus();
        }

        void QueueFocus() => DispatcherQueue.TryEnqueue(() =>
        {
            if (!page.IsLoaded || !ReferenceEquals(NavFrame.Content, page) ||
                !ReferenceEquals(NavView.SelectedItem, selection) || IsCommandConsoleOpen || HasOpenModalDialog())
                return;

            if (FocusManager.FindFirstFocusableElement(page) is not Control target ||
                !target.Focus(FocusState.Keyboard))
                Log.Warning("No keyboard target for workspace shortcut to {Page}", page.GetType().Name);
        });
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
            _consoleHeightState.Reflow(AvailableConsoleHeight);
            ApplyConsoleHeight();
            ConsoleSplitter.Visibility = Visibility.Visible;
            ConsolePane.Visibility = Visibility.Visible;
            ConsolePane.ViewModel.IsExpanded = true;
            DispatcherQueue.TryEnqueue(ConsolePane.FocusInput);
            return;
        }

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
            FooterRow.ActualHeight,
            ConsoleSplitter.Height);

    private void ConsoleSplitter_ResizeRequested(
        object sender,
        GridSplitterResizeEventArgs e)
    {
        if (ConsolePane.Visibility != Visibility.Visible)
            return;

        var maximum = AvailableConsoleHeight;
        var target = e.Target switch
        {
            GridSplitterResizeTarget.Minimum => ConsolePaneSplitterTarget.Minimum,
            GridSplitterResizeTarget.Maximum => ConsolePaneSplitterTarget.Maximum,
            _ => ConsolePaneSplitterTarget.Relative
        };
        _consoleHeightState.ApplySplitterTarget(
            target,
            ConsoleContentRow.ActualHeight,
            e.HeightDelta,
            maximum);

        ApplyConsoleHeight();
    }

    private void ToggleConsoleHeight()
    {
        if (ConsolePane.Visibility != Visibility.Visible)
            return;

        _consoleHeightState.ToggleExpanded(AvailableConsoleHeight);
        ApplyConsoleHeight();
    }

    private void ApplyConsoleHeight()
    {
        var available = AvailableConsoleHeight;
        ConsoleContentRow.MinHeight = Math.Min(MinimumConsoleHeight, available);
        ConsoleContentRow.MaxHeight = available;
        ConsoleContentRow.Height = new GridLength(_consoleHeightState.Height);
        ConsolePane.SetHeightExpansionState(_consoleHeightState.IsExpanded);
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
                        NavigateToHome("rename");
                        break;
                    case "episodes":
                        NavigateToHome("episodes");
                        break;
                    case "subtitles":
                        NavigateToHome("subtitles");
                        break;
                    case "checksums":
                        NavigateToHome("checksums");
                        break;
                    case "filter":
                        NavigateToHome("filter");
                        break;
                    case "list":
                        NavigateToHome("list");
                        break;
                    case "history":
                        NavigateToPage(typeof(HistoryPage));
                        break;
                    case "help":
                        NavigateToPage(typeof(HelpPage));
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
    public void NavigateToHome(string? section = null, bool firstRun = false)
    {
        var mode = NormalizeHomeMode(section);
        SetSelectedItem(HomeItemForMode(mode));
        if (!firstRun &&
            NavFrame.CurrentSourcePageType == typeof(HomePage) &&
            string.Equals(_currentHomeMode, mode, StringComparison.Ordinal))
        {
            return;
        }

        NavFrame.Navigate(
            typeof(HomePage),
            firstRun ? "first-run" : mode);
    }

    /// <summary>
    /// Completes after the current page has loaded and attached its status handlers, so work
    /// started afterwards is observed from its busy state to its result.
    /// </summary>
    public async Task WhenCurrentPageLoadedAsync()
    {
        if (NavFrame.Content is not FrameworkElement page || page.IsLoaded)
            return;

        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(object sender, RoutedEventArgs e) => loaded.TrySetResult();
        page.Loaded += OnLoaded;
        try
        {
            // Loaded always follows navigation in an activated window; the delay only keeps a
            // startup Explorer selection from waiting forever if that ever stops being true.
            await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            page.Loaded -= OnLoaded;
        }
    }

    /// <summary>
    /// Programmatically navigates to the Settings page.
    /// </summary>
    public void NavigateToSettings()
    {
        if (NavView.SettingsItem is { } settingsItem)
            SetSelectedItem(settingsItem);

        NavFrame.Navigate(typeof(SettingsPage));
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

    private void SelectNavigationItem(string pageKey, string? section = null)
    {
        object? item = pageKey switch
        {
            "home" => HomeItemForMode(NormalizeHomeMode(section)),
            "settings" => NavView.SettingsItem,
            "history" => HistoryNavigationItem,
            "help" => HelpNavigationItem,
            "about" => AboutNavigationItem,
            _ => null
        };

        if (item is not null)
            SetSelectedItem(item);
    }

    private void NavFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (IsWalking && !_navigatingTour)
            StopWalkthrough(restorePage: false);

        // Rename keeps its page while the user is in Settings; bring it up to a theme or Font size changed there.
        ThemeRefresh.RefreshWhenShown(e.Content as FrameworkElement);

        if (e.SourcePageType == typeof(HomePage))
        {
            _currentHomeMode =
                e.Parameter is string section
                    ? NormalizeHomeMode(section)
                    : "rename";
            SetSelectedItem(HomeItemForMode(_currentHomeMode));
        }
        else
        {
            ClearShellStatus();
            if (e.SourcePageType == typeof(HistoryPage))
                SetSelectedItem(HistoryNavigationItem);
            else if (e.SourcePageType == typeof(HelpPage))
                SetSelectedItem(HelpNavigationItem);
            else if (e.SourcePageType == typeof(AboutPage))
                SetSelectedItem(AboutNavigationItem);
            else if (e.SourcePageType == typeof(SettingsPage) &&
                     NavView.SettingsItem is { } settingsItem)
                SetSelectedItem(settingsItem);
        }

        if (e.NavigationMode == Microsoft.UI.Xaml.Navigation.NavigationMode.Back &&
            NavView.SelectedItem is Control selected)
        {
            DispatcherQueue.TryEnqueue(() => RestoreFocusAfterBack(selected));
        }
    }

    private void RestoreFocusAfterBack(Control selected)
    {
        if (NavView.DisplayMode != NavigationViewDisplayMode.Minimal &&
            selected.Focus(FocusState.Programmatic))
        {
            return;
        }

        if (FocusManager.FindFirstFocusableElement(NavFrame) is Control pageTarget &&
            pageTarget.Focus(FocusState.Programmatic))
        {
            return;
        }

        NavView.Focus(FocusState.Programmatic);
    }

    private static string NormalizeHomeMode(string? section) =>
        section switch
        {
            "episodes" => "episodes",
            "subtitles" => "subtitles",
            "checksums" => "checksums",
            "filter" => "filter",
            "list" => "list",
            _ => "rename"
        };

    private static string HomeModeKey(int index) =>
        index switch
        {
            1 => "episodes",
            2 => "subtitles",
            3 => "checksums",
            4 => "filter",
            5 => "list",
            _ => "rename"
        };

    private NavigationViewItem HomeItemForMode(string mode) =>
        mode switch
        {
            "episodes" => EpisodesNavigationItem,
            "subtitles" => SubtitlesNavigationItem,
            "checksums" => ChecksumsNavigationItem,
            "filter" => FilterNavigationItem,
            "list" => ListNavigationItem,
            _ => HomeNavigationItem
        };

    internal void UpdateShellStatus(
        string panelName,
        string message,
        string metrics,
        string compactMetrics,
        bool hasLoadedItems,
        bool isError,
        bool isBusy)
    {
        _shellStatusMessage = message;
        _shellStatusMetrics = metrics;
        _shellCompactStatusMetrics = compactMetrics;
        _shellStatusHasLoadedItems = hasLoadedItems;
        _shellStatusIsError = isError;
        StatusBarGrid.Visibility = Visibility.Visible;
        StatusBusyRing.IsActive = isBusy;
        ToolTipService.SetToolTip(StatusMessageText, message);
        ToolTipService.SetToolTip(StatusMetricsText, metrics);
        AutomationProperties.SetName(
            StatusBarGrid,
            HomeShellStatusLayoutPolicy.GetAccessibleName(panelName, message, metrics));
        var metricsName = UiText.Format("ShellPanelMetrics", panelName, metrics);
        AutomationProperties.SetHelpText(StatusBarGrid, metricsName);
        AutomationProperties.SetName(
            StatusMessageText,
            string.IsNullOrWhiteSpace(message) ? panelName : $"{panelName}: {message}");
        AutomationProperties.SetName(StatusMetricsText, metricsName);
        ApplyShellStatusPresentation();
    }

    internal void AnnounceShellStatus(string announcement) =>
        LiveRegionAnnouncer.Raise(StatusMessageText, announcement);

    private void ClearShellStatus()
    {
        _shellStatusMessage = string.Empty;
        _shellStatusMetrics = string.Empty;
        _shellCompactStatusMetrics = string.Empty;
        _shellStatusHasLoadedItems = false;
        _shellStatusIsError = false;
        StatusBusyRing.IsActive = false;
        ApplyShellStatusPresentation();
        AutomationProperties.SetName(StatusBarGrid, UiText.Get("ShellStatus"));
        AutomationProperties.SetName(StatusMessageText, UiText.Get("ShellStatus"));
        AutomationProperties.SetName(StatusMetricsText, UiText.Get("ShellMetrics"));
        AutomationProperties.SetHelpText(StatusBarGrid, string.Empty);
    }

    private void ApplyShellStatusPresentation()
    {
        var presentation = HomeShellStatusLayoutPolicy.GetPresentation(
            StatusBarGrid.ActualWidth,
            _shellStatusMessage,
            _shellStatusMetrics,
            _shellCompactStatusMetrics,
            _shellStatusHasLoadedItems,
            _shellStatusIsError);
        StatusMessageText.Text = presentation.Message;
        StatusMetricsText.Text = presentation.Metrics;
        var stacked = StatusBarGrid.ActualWidth < HomeShellStatusLayoutPolicy.FullStatusMinimumWidth &&
            (presentation.Message.Length > 0 || presentation.Metrics.Length > 0);
        Grid.SetRow(FooterVersion, stacked ? 1 : 0);
        Grid.SetColumn(FooterVersion, stacked ? 0 : 1);
        Grid.SetColumnSpan(FooterVersion, stacked ? 3 : 1);
        var metricsOnly = stacked && presentation.Message.Length == 0;
        Grid.SetColumn(StatusMetricsText, metricsOnly ? 0 : 2);
        Grid.SetColumnSpan(StatusMetricsText, metricsOnly ? 3 : 1);
        Grid.SetColumnSpan(StatusMessageText, stacked && presentation.Metrics.Length == 0 ? 3 : 1);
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
