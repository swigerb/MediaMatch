using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace MediaMatch.App.Services;

/// <summary>Owns one return from an asynchronous command, never the user's next interaction.</summary>
internal sealed class CommandFocusReturn : IDisposable
{
    private readonly Page _page;
    private readonly XamlRoot _xamlRoot;
    private readonly UIElement _root;
    private readonly DependencyObject? _captured;
    private readonly FocusState _focusState;
    private readonly KeyEventHandler _keyHandler;
    private readonly PointerEventHandler _pointerHandler;
    private DependencyObject? _displacedTo;
    private bool _abandoned;

    public CommandFocusReturn(Page page, Control invoker)
    {
        _page = page;
        _xamlRoot = page.XamlRoot;
        _root = _xamlRoot.Content;
        _captured = FocusManager.GetFocusedElement(_xamlRoot) as DependencyObject;
        _focusState = (_captured as Control ?? invoker).FocusState == FocusState.Keyboard
            ? FocusState.Keyboard
            : FocusState.Programmatic;
        _keyHandler = (_, _) => ObserveInput();
        _pointerHandler = (_, _) => ObserveInput();
        _root.AddHandler(UIElement.PreviewKeyDownEvent, _keyHandler, true);
        _root.AddHandler(UIElement.PointerPressedEvent, _pointerHandler, true);
        _root.GettingFocus += OnGettingFocus;
        _page.Unloaded += OnUnloaded;
        App.MainWindow.Activated += OnWindowActivated;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => _abandoned = true;

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
            _abandoned = true;
    }

    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        // Record *why* focus moved. Match disabling itself relocates to Add files;
        // rebuilding History can relocate to Export. Neither control is intrinsically
        // "lost": a user can intentionally go to exactly the same control.
        if (InDialog(args.NewFocusedElement) || App.MainWindow.HasOpenModalDialog())
            return;
        if (!IsUsable(args.OldFocusedElement) || InDialog(args.OldFocusedElement))
            _displacedTo = args.NewFocusedElement;
        else if (args.NewFocusedElement != _captured && IsUsable(args.NewFocusedElement))
            _abandoned = true;
    }

    private static bool InDialog(DependencyObject? element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is ContentDialog)
                return true;
        return false;
    }

    private void ObserveInput()
    {
        // Escape, Enter and pointer input inside the modal belong to this operation.
        // Tab or click in the underlying window means that the user has moved on,
        // even if they chose the very same element WinUI normally relocates to.
        if (!App.MainWindow.HasOpenModalDialog())
            _abandoned = true;
    }

    public async Task RestoreAsync(
        Func<IEnumerable<Control?>> candidates,
        bool restoreCapturedElement = true)
    {
        // Matched row additions, command enablement and the dialog's own focus return
        // can still be queued at normal priority when ExecuteAsync completes.
        var settled = new TaskCompletionSource();
        if (!_page.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => settled.SetResult()))
            return;
        await settled.Task;
        if (_abandoned || !_page.IsLoaded || _page.XamlRoot != _xamlRoot || App.MainWindow.HasOpenModalDialog())
            return;

        _page.UpdateLayout();
        var focused = FocusManager.GetFocusedElement(_xamlRoot) as DependencyObject;
        var identity = Identity(focused);
        if (!FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: focused is not null,
                focusedAutomationId: identity,
                focusedIsUsable: IsUsable(focused),
                isCapturedElement: focused == _captured,
                restoreCapturedElement: restoreCapturedElement,
                isCommandFallback: focused == _displacedTo && focused != _captured,
                userIntervened: _abandoned))
            return;

        var available = candidates().Select(target => new FocusReturnCandidate<Control>(
            Identity(target), target, target is not null && CanReceiveFocus(target)));
        foreach (var target in FocusReturnPolicy.OrderAvailable(available))
        {
            if (target.Focus(_focusState))
            {
                target.StartBringIntoView();
                return;
            }
        }
    }

    internal static bool CanReceiveFocus(Control control) =>
        control.ActualWidth > 0 && control.ActualHeight > 0 && IsUsable(control);

    private static bool IsUsable(DependencyObject? element)
    {
        if (element is null or Page or Frame)
            return false;
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (!FocusReturnPolicy.IsUsableFocusedElement(
                    hasElement: true,
                    isControl: current is Control,
                    isFrameworkElement: current is FrameworkElement,
                    isLoaded: current is FrameworkElement { IsLoaded: true },
                    isEnabled: current is not Control { IsEnabled: false },
                    isVisible: current is not UIElement { Visibility: Visibility.Collapsed }))
                return false;
        }
        return true;
    }

    private static string Identity(DependencyObject? element) =>
        element is null ? string.Empty : FocusReturnPolicy.ResolveCandidateIdentity(
            AutomationProperties.GetAutomationId(element), (element as FrameworkElement)?.Name, element.GetType().Name);

    public void Dispose()
    {
        _root.GettingFocus -= OnGettingFocus;
        App.MainWindow.Activated -= OnWindowActivated;
        _root.RemoveHandler(UIElement.PreviewKeyDownEvent, _keyHandler);
        _root.RemoveHandler(UIElement.PointerPressedEvent, _pointerHandler);
        _page.Unloaded -= OnUnloaded;
    }
}
