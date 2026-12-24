using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace MediaMatch.App.Pages;

public sealed partial class HistoryPage : Page
{
    private sealed record FocusRequest(
        UIElement Root,
        DependencyObject? InitialFocus,
        Control? Invoker,
        FocusState State,
        int SessionIndex)
    {
        public bool ShowResult { get; set; }
    }

    public HistoryViewModel ViewModel { get; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers;
    private readonly PointerEventHandler _pointerPressed;
    private FocusRequest? _pendingFocus;

    public HistoryPage()
    {
        _pointerPressed = OnPointerPressed;
        ViewModel = App.GetService<HistoryViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
        _liveRegionObservers =
        [
            new(
                ViewModel,
                nameof(HistoryViewModel.StatusMessage),
                () => ViewModel.StatusAnnouncement,
                text => LiveRegionAnnouncer.Raise(HistoryStatusText, text)),
            new(
                ViewModel,
                nameof(HistoryViewModel.HasNoSearchResults),
                () => ViewModel.HasNoSearchResults && !ViewModel.IsReverting
                    ? NoMatchingSessionsText.Text
                    : string.Empty,
                text => LiveRegionAnnouncer.Raise(NoMatchingSessionsText, text))
        ];
        Loaded += HistoryPage_Loaded;
        Unloaded += (_, _) =>
        {
            CancelFocusReturn();
            foreach (var observer in _liveRegionObservers)
                observer.Detach();
            ViewModel.RevertCompleted -= ViewModel_RevertCompleted;
        };
    }

    private async void HistoryPage_Loaded(object sender, RoutedEventArgs e)
    {
        foreach (var observer in _liveRegionObservers)
            observer.Attach();
        ViewModel.RevertCompleted -= ViewModel_RevertCompleted;
        ViewModel.RevertCompleted += ViewModel_RevertCompleted;
        var request = CaptureFocus();
        await ViewModel.LoadHistoryCommand.ExecuteAsync(null);
        QueueFocusReturn(request);
    }

    private async void RevertSession_Click(object sender, RoutedEventArgs args) =>
        await RunRevertAsync(RevertSessionButton, ViewModel.RevertSelectedCommand);

    private async void RevertCheckedFiles_Click(object sender, RoutedEventArgs args) =>
        await RunRevertAsync(RevertCheckedFilesButton, ViewModel.RevertCheckedFilesCommand);

    private async Task RunRevertAsync(Control invoker, IAsyncRelayCommand command)
    {
        if (!command.CanExecute(null)) return;

        var request = CaptureFocus(invoker);
        try
        {
            await command.ExecuteAsync(null);
        }
        finally
        {
            QueueFocusReturn(request);
        }
    }

    private void ViewModel_RevertCompleted(object? sender, EventArgs args)
    {
        // Cancel does not publish a result, even if a previous success is still open.
        if (_pendingFocus is { Invoker: not null } request)
            request.ShowResult = ViewModel.LastRevertSucceeded;
    }

    private FocusRequest CaptureFocus(Control? invoker = null)
    {
        CancelFocusReturn();
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        var state = (invoker ?? focused as Control)?.FocusState;
        _pendingFocus = new FocusRequest(
            XamlRoot.Content, focused, invoker,
            state is FocusState.Keyboard or FocusState.Pointer ? state.Value : FocusState.Programmatic,
            HistorySessionList.SelectedIndex);
        _pendingFocus.Root.PreviewKeyDown += OnPreviewKeyDown;
        _pendingFocus.Root.AddHandler(UIElement.PointerPressedEvent, _pointerPressed, handledEventsToo: true);
        _pendingFocus.Root.GettingFocus += OnGettingFocus;
        App.MainWindow.Activated += OnWindowActivated;
        return _pendingFocus;
    }

    private void CancelFocusReturn()
    {
        if (_pendingFocus is not { } request) return;

        request.Root.PreviewKeyDown -= OnPreviewKeyDown;
        request.Root.RemoveHandler(UIElement.PointerPressedEvent, _pointerPressed);
        request.Root.GettingFocus -= OnGettingFocus;
        App.MainWindow.Activated -= OnWindowActivated;
        _pendingFocus = null;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
            CancelFocusReturn();
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Escape or VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu) &&
            !App.MainWindow.HasOpenModalDialog())
            CancelFocusReturn();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!App.MainWindow.HasOpenModalDialog())
            CancelFocusReturn();
    }

    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        // UIA can move through the window footer to Export without sending a key.
        // An automatic fallback from a disabled command or a dialog is not user input.
        if (_pendingFocus is { } request && !ReferenceEquals(request.Invoker, args.NewFocusedElement) &&
            CanFocusIn(args.OldFocusedElement, request.Root) && CanFocusIn(args.NewFocusedElement, request.Root) &&
            !App.MainWindow.HasOpenModalDialog())
        {
            CancelFocusReturn();
        }
    }

    private void QueueFocusReturn(FocusRequest request, bool retry = false)
    {
        var priority = request.ShowResult ? DispatcherQueuePriority.Low : DispatcherQueuePriority.High;
        if (ReferenceEquals(request, _pendingFocus) &&
            !DispatcherQueue.TryEnqueue(priority, () => RestoreHistoryFocus(request, retry)))
            CancelFocusReturn();
    }

    private void RestoreHistoryFocus(FocusRequest request, bool retry)
    {
        if (!ReferenceEquals(request, _pendingFocus)) return;
        if (!IsLoaded || !ReferenceEquals(Frame?.Content, this) || XamlRoot is not { } root ||
            !ReferenceEquals(root.Content, request.Root) || App.MainWindow.HasOpenModalDialog())
        {
            CancelFocusReturn();
            return;
        }

        UpdateLayout();
        if (!ReferenceEquals(request, _pendingFocus)) return;

        var showResult = request.ShowResult && ViewModel.IsRevertResultOpen && ViewModel.LastRevertSucceeded;
        var focusedElement = FocusManager.GetFocusedElement(root) as DependencyObject;
        if (!ShouldRestore(request, focusedElement, showResult))
        {
            CancelFocusReturn();
            return;
        }

        var resultDismiss = showResult
            ? FindDescendant<Button>(HistoryRevertResultInfoBar, button => CanFocusIn(button, this))
            : null;
        if (resultDismiss is not null)
        {
            AutomationProperties.SetAutomationId(resultDismiss, "HistoryRevertResultDismiss");
            resultDismiss.UseSystemFocusVisuals = true;
        }
        else if (showResult && !retry)
        {
            QueueFocusReturn(request, retry: true);
            return;
        }

        CancelFocusReturn();

        var sessionIndex = FocusReturnPolicy.SelectHistorySessionIndex(
            HistorySessionList.SelectedIndex >= 0 ? HistorySessionList.SelectedIndex : request.SessionIndex,
            HistorySessionList.Items.Count);
        var sessionHeader = sessionIndex is int index
            ? HistorySessionList.ContainerFromIndex(index) as Control
            : null;
        foreach (var target in FocusReturnPolicy.OrderHistoryTargets(
            showResult,
            Candidate(resultDismiss),
            Candidate(request.Invoker),
            Candidate(sessionHeader, "HistorySessionHeader"),
            Candidate(sessionIndex is null ? null : HistorySessionList),
            Candidate(RevertSessionButton),
            Candidate(ViewModel.IsEmpty ? EmptyHistoryRenameLink : HistorySearchBox)))
        {
            if (target.Focus(request.State))
            {
                target.StartBringIntoView();
                return;
            }
        }
    }

    private bool ShouldRestore(FocusRequest request, DependencyObject? focusedElement, bool showResult)
    {
        if (focusedElement is null || !IsUsableFocusedElement(focusedElement) ||
            FocusReturnPolicy.IsTitleBarNavigationPart(FocusReturnPolicy.ResolveFocusIdentity(
                AutomationProperties.GetAutomationId(focusedElement), GetElementName(focusedElement))))
            return true;

        if (request.Invoker is null) return false;
        if (ReferenceEquals(focusedElement, request.Invoker)) return showResult;
        return ReferenceEquals(focusedElement, request.InitialFocus) ||
            (focusedElement is Control && (AncestorsAndSelf(focusedElement).Contains(HistoryCommandBar) ||
                AncestorsAndSelf(focusedElement).Contains(HistoryRevertResultInfoBar)));
    }

    private void ReturnToRename_Click(object sender, RoutedEventArgs args) =>
        App.MainWindow.NavigateToHome("rename");

    public static AutomationLiveSetting ResultLiveSetting(InfoBarSeverity severity) =>
        severity is InfoBarSeverity.Error or InfoBarSeverity.Warning
            ? AutomationLiveSetting.Assertive
            : AutomationLiveSetting.Polite;

    public static string EntryAutomationName(string originalPath, string newPath) =>
        UiText.Format("ReviewRenamedTo", Path.GetFileName(originalPath), Path.GetFileName(newPath));

    public static string RevealAutomationName(string newFileName) =>
        UiText.Format("ReviewRevealInExplorer", newFileName);

    private async void RevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: HistoryEntryViewModel entry })
            await ViewModel.RevealEntryCommand.ExecuteAsync(entry);
    }

    private FocusReturnCandidate<Control> Candidate(Control? control, string fallbackId = "") =>
        new(FocusReturnPolicy.ResolveCandidateIdentity(
                control is null ? null : AutomationProperties.GetAutomationId(control), control?.Name, fallbackId),
            control,
            CanFocusIn(control, this));

    private bool CanFocusIn(DependencyObject? element, UIElement scope) =>
        element is Control { ActualWidth: > 0, ActualHeight: > 0 } &&
        IsUsableFocusedElement(element) &&
        AncestorsAndSelf(element).TakeWhile(parent => parent is not (TitleBar or ContentDialog)).Contains(scope);

    private static string? GetElementName(DependencyObject element) =>
        element switch
        {
            FrameworkElement frameworkElement => frameworkElement.Name,
            Microsoft.UI.Xaml.Documents.TextElement textElement => textElement.Name,
            _ => null
        };

    private bool IsUsableFocusedElement(DependencyObject element) =>
        element is not (Page or Microsoft.UI.Xaml.Controls.Frame) &&
        FocusReturnPolicy.IsUsableFocusedElement(
            hasElement: true,
            isControl: element is Control,
            isFrameworkElement: element is FrameworkElement,
            isLoaded: element is FrameworkElement { IsLoaded: true } loaded && ReferenceEquals(loaded.XamlRoot, XamlRoot),
            isEnabled: element is not Control control || control.IsEnabled,
            isVisible: element is not FrameworkElement visual ||
                !AncestorsAndSelf(visual).Any(parent => parent is UIElement { Visibility: Visibility.Collapsed }));

    private static IEnumerable<DependencyObject> AncestorsAndSelf(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            yield return current;
    }

    private static T? FindDescendant<T>(
        DependencyObject root,
        Func<T, bool> predicate)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match && predicate(match))
                return match;
            var descendant = FindDescendant(child, predicate);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }
}
