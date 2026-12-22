using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace MediaMatch.App.Services;

/// <summary>One pending, non-modal focus return per page.</summary>
internal sealed class PageFocusReturn
{
    internal sealed record Request(
        UIElement Root,
        DependencyObject? InitialFocus,
        Control? Target,
        DependencyObject? ActionGroup,
        FocusState State)
    {
        public FocusReturnPolicy Policy { get; } = new();
        public Func<ListViewItem, bool>? TryFollowRemoval { get; set; }
        public ListViewItem? RemovalFallback { get; private set; }

        public bool RecordRemovalFallback(DependencyObject? focused)
        {
            if (focused is not ListViewItem item || TryFollowRemoval?.Invoke(item) != true)
                return false;

            RemovalFallback = item;
            return true;
        }
    }

    private readonly Page _page;
    private readonly PointerEventHandler _pointerPressed;
    private Request? _pending;

    public PageFocusReturn(Page page)
    {
        _page = page;
        _pointerPressed = OnPointerPressed;
    }

    public Request Capture(Control? button = null, bool isShortcut = false)
    {
        Cancel();
        var root = _page.XamlRoot;
        var focused = FocusManager.GetFocusedElement(root) as DependencyObject;
        var target = button is null ? null :
            FocusReturnPolicy.ResolveInvoker(button, focused as Control, isShortcut);
        var state = isShortcut ? FocusState.Keyboard : (button ?? focused as Control)?.FocusState;
        _pending = new Request(
            root.Content, focused, target, GetActionGroup(target),
            state is FocusState.Keyboard or FocusState.Pointer ? state.Value : FocusState.Programmatic);

        // Watch the whole window, including the navigation pane. A focus change
        // alone isn't evidence of intent: disabling a command moves focus too.
        _pending.Root.PreviewKeyDown += OnPreviewKeyDown;
        _pending.Root.AddHandler(UIElement.PointerPressedEvent, _pointerPressed, handledEventsToo: true);
        _pending.Root.GettingFocus += OnGettingFocus;
        App.MainWindow.Activated += OnWindowActivated;
        return _pending;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
            Cancel();
    }

    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (_pending is not { } request)
            return;

        // When a focused item leaves the list, WinUI can park focus on another
        // container instead of the title bar. Remember only that specific transfer.
        if ((args.OldFocusedElement is null ||
             ReferenceEquals(args.OldFocusedElement, request.RemovalFallback ?? request.Target) ||
             ReferenceEquals(args.OldFocusedElement, request.ActionGroup)) &&
            request.RecordRemovalFallback(args.NewFocusedElement))
        {
            return;
        }

        // UIA can move through the window footer and back to a toolbar command
        // without a key or pointer event. Only return targets are page-scoped.
        if (!ReferenceEquals(request.Target, args.NewFocusedElement) &&
            IsUsableControlIn(args.OldFocusedElement, request.Root) &&
            IsUsableControlIn(args.NewFocusedElement, request.Root) &&
            !App.MainWindow.HasOpenModalDialog())
        {
            request.Policy.ObserveInput(isDialogInput: false);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Escape or VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu))
            _pending?.Policy.ObserveInput(App.MainWindow.HasOpenModalDialog());
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs args) =>
        _pending?.Policy.ObserveInput(App.MainWindow.HasOpenModalDialog());

    // A late handoff must not cancel the observer for a newer command.
    public bool TryRelease(Request? request)
    {
        if (request is null || !ReferenceEquals(request, _pending))
            return false;

        Cancel();
        return true;
    }

    public void Cancel()
    {
        if (_pending is not { } request)
            return;

        request.Root.PreviewKeyDown -= OnPreviewKeyDown;
        request.Root.RemoveHandler(UIElement.PointerPressedEvent, _pointerPressed);
        request.Root.GettingFocus -= OnGettingFocus;
        App.MainWindow.Activated -= OnWindowActivated;
        _pending = null;
    }

    public void Queue(
        Request request,
        Func<IEnumerable<Control>> getTargets,
        bool restoreCapturedElement = true,
        DispatcherQueuePriority priority = DispatcherQueuePriority.Low)
    {
        if (ReferenceEquals(request, _pending) && !_page.DispatcherQueue.TryEnqueue(priority, Restore))
            Cancel();

        void Restore()
        {
            if (!ReferenceEquals(request, _pending))
                return;

            Cancel();
            if (!_page.IsLoaded || !ReferenceEquals(_page.Frame?.Content, _page) ||
                _page.XamlRoot is not { } root || !ReferenceEquals(root.Content, request.Root) ||
                App.MainWindow.HasOpenModalDialog())
            {
                return;
            }

            _page.UpdateLayout();
            var focused = FocusManager.GetFocusedElement(root) as DependencyObject;
            var isCaptured = ReferenceEquals(focused, request.Target);
            if (!request.Policy.ShouldRestore(
                    hasFocusedElement: focused is not null,
                    focusedAutomationId: focused is null ? null : FocusReturnPolicy.ResolveFocusIdentity(
                        AutomationProperties.GetAutomationId(focused), GetElementName(focused)),
                    focusedIsUsable: IsUsableFocusedElement(focused),
                    isCapturedElement: isCaptured,
                    restoreCapturedElement: restoreCapturedElement,
                    isCommandFallback: !isCaptured && IsCommandFallback(request, focused)))
            {
                return;
            }

            foreach (var target in getTargets())
            {
                if ((ReferenceEquals(target, focused) && target.FocusState == request.State) ||
                    target.Focus(request.State))
                {
                    target.StartBringIntoView();
                    return;
                }
            }
        }
    }

    private static string? GetElementName(DependencyObject element) => element switch
    {
        FrameworkElement frameworkElement => frameworkElement.Name,
        Microsoft.UI.Xaml.Documents.TextElement textElement => textElement.Name,
        _ => null
    };

    public FocusReturnCandidate<Control> Candidate(Control? control, string fallbackId = "") =>
        new(FocusReturnPolicy.ResolveCandidateIdentity(
                control is null ? null : AutomationProperties.GetAutomationId(control),
                control?.Name, fallbackId),
            control,
            CanReceiveFocus(control));

    public bool CanReceiveFocus(Control? control) => IsUsableControlIn(control, _page);

    // Disabling/removing a command, closing a dialog or falling back to the
    // title bar can move focus automatically. None is evidence of user intent.
    private bool IsUsableControlIn(DependencyObject? element, UIElement scope) =>
        element is Control { ActualWidth: > 0, ActualHeight: > 0 } &&
        IsUsableFocusedElement(element) &&
        AncestorsAndSelf(element)
            .TakeWhile(parent => parent is not (TitleBar or ContentDialog))
            .Contains(scope);

    private bool IsUsableFocusedElement(DependencyObject? element) =>
        FocusReturnPolicy.IsUsableFocusedElement(
            hasElement: element is not null,
            isControl: element is Control,
            isFrameworkElement: element is FrameworkElement,
            isLoaded: element is FrameworkElement { IsLoaded: true } loaded &&
                ReferenceEquals(loaded.XamlRoot, _page.XamlRoot),
            isEnabled: element is not Control control || control.IsEnabled,
            isVisible: element is not FrameworkElement visual ||
                !AncestorsAndSelf(visual).Any(parent => parent is UIElement { Visibility: Visibility.Collapsed }),
            isPageOrFrame: element is Page or Frame);

    // Capture the group before the command disables or removes its invoker.
    // WinUI can advance to Add files, Export, an adjacent Undo action, or
    // another control in the row where the shortcut was pressed.
    private static DependencyObject? GetActionGroup(Control? origin) =>
        origin is null ? null :
            AncestorsAndSelf(origin).FirstOrDefault(parent => parent is CommandBar or ListViewItem) ??
            origin.Parent as StackPanel;

    private static bool IsCommandFallback(Request request, DependencyObject? focused) =>
        request.Target is not null &&
        (ReferenceEquals(focused, request.InitialFocus) ||
         (request.RemovalFallback is not null && ReferenceEquals(focused, request.RemovalFallback)) ||
         (request.ActionGroup is { } group && focused is Control && AncestorsAndSelf(focused).Contains(group)));

    private static IEnumerable<DependencyObject> AncestorsAndSelf(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            yield return current;
    }
}
