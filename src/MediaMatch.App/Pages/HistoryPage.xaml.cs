using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace MediaMatch.App.Pages;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers;
    private int? _pendingHistoryFocusSessionIndex;
    private Control? _pendingHistoryFocusTarget;
    private FocusState _pendingHistoryFocusState;

    public HistoryPage()
    {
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
                nameof(HistoryViewModel.LastUndoSummary),
                () => ViewModel.LastUndoSummary,
                text => LiveRegionAnnouncer.Raise(LastUndoSummaryText, text)),
            new(
                ViewModel,
                nameof(HistoryViewModel.HasNoSearchResults),
                () => ViewModel.HasNoSearchResults
                    ? NoMatchingSessionsText.Text
                    : string.Empty,
                text => LiveRegionAnnouncer.Raise(NoMatchingSessionsText, text))
        ];
        Loaded += HistoryPage_Loaded;
        Unloaded += (_, _) =>
        {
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
        await ViewModel.LoadHistoryCommand.ExecuteAsync(null);
    }

    private async void UndoSelectedSession_Click(
        object sender,
        RoutedEventArgs args)
    {
        if (!ViewModel.RevertSelectedCommand.CanExecute(null))
            return;

        var focusTarget =
            FocusManager.GetFocusedElement(XamlRoot) as Control ??
            UndoSelectedSessionButton;
        _pendingHistoryFocusTarget = focusTarget;
        _pendingHistoryFocusState = focusTarget.FocusState;
        _pendingHistoryFocusSessionIndex =
            ViewModel.FilteredSessions.IndexOf(ViewModel.SelectedSession!);
        try
        {
            await ViewModel.RevertSelectedCommand.ExecuteAsync(null);
        }
        finally
        {
            _pendingHistoryFocusSessionIndex = null;
            _pendingHistoryFocusTarget = null;
            _pendingHistoryFocusState = FocusState.Unfocused;
        }
    }

    private void ViewModel_RevertCompleted(object? sender, EventArgs args)
    {
        var previousSessionIndex = _pendingHistoryFocusSessionIndex ?? 0;
        var focusTarget =
            _pendingHistoryFocusTarget ?? UndoSelectedSessionButton;
        var originalFocusState = _pendingHistoryFocusState;
        DispatcherQueue.TryEnqueue(() =>
            RestoreHistoryRevertFocus(
                previousSessionIndex,
                focusTarget,
                originalFocusState,
                ViewModel.LastRevertSucceeded));
    }

    private void RestoreHistoryRevertFocus(
        int previousSessionIndex,
        Control focusTarget,
        FocusState originalFocusState,
        bool restoreResultHeader,
        int retryCount = 0)
    {
        var focusedElement =
            FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        if (!FocusReturnPolicy.ShouldRestore(
                hasFocusedElement: focusedElement is not null,
                focusedAutomationId: focusedElement is null
                    ? null
                    : FocusReturnPolicy.ResolveFocusIdentity(
                        AutomationProperties.GetAutomationId(focusedElement),
                        GetElementName(focusedElement)),
                focusedIsUsable: IsUsableFocusedElement(focusedElement),
                isCapturedElement: ReferenceEquals(
                    focusedElement,
                    focusTarget),
                restoreCapturedElement: restoreResultHeader))
        {
            return;
        }

        if (restoreResultHeader)
        {
            LastUndoResultExpander.UpdateLayout();
            var headerToggle =
                FindDescendant<ToggleButton>(
                    LastUndoResultExpander,
                    toggle =>
                        toggle.Name == "ExpanderHeader" &&
                        toggle.IsLoaded &&
                        toggle.Visibility == Visibility.Visible) ??
                FindDescendant<ToggleButton>(
                    LastUndoResultExpander,
                    toggle =>
                        toggle.IsLoaded &&
                        toggle.Visibility == Visibility.Visible);
            if (headerToggle is not null)
            {
                AutomationProperties.SetAutomationId(
                    headerToggle,
                    "HistoryRevertResultToggle");
                headerToggle.UseSystemFocusVisuals = true;
                var focusState =
                    originalFocusState == FocusState.Keyboard
                        ? FocusState.Keyboard
                        : FocusState.Programmatic;
                if (headerToggle.Focus(focusState))
                    return;
            }

            if (retryCount == 0)
            {
                DispatcherQueue.TryEnqueue(() =>
                    RestoreHistoryRevertFocus(
                        previousSessionIndex,
                        focusTarget,
                        originalFocusState,
                        restoreResultHeader,
                        retryCount + 1));
                return;
            }
        }

        var sessionIndex = FocusReturnPolicy.SelectHistorySessionIndex(
            previousSessionIndex,
            HistorySessionList.Items.Count);
        var sessionHeader = sessionIndex is int index
            ? HistorySessionList.ContainerFromIndex(index) as Control
            : null;
        var candidates = new[]
        {
            new FocusReturnCandidate<Control>(
                "HistorySessionHeader",
                sessionHeader,
                CanReceiveFocus(sessionHeader)),
            new FocusReturnCandidate<Control>(
                "HistorySessionList",
                HistorySessionList,
                CanReceiveFocus(HistorySessionList)),
            new FocusReturnCandidate<Control>(
                "UndoSelectedSessionButton",
                UndoSelectedSessionButton,
                CanReceiveFocus(UndoSelectedSessionButton)),
            new FocusReturnCandidate<Control>(
                "HistorySearchBox",
                HistorySearchBox,
                CanReceiveFocus(HistorySearchBox))
        };
        foreach (var target in FocusReturnPolicy.OrderAvailable(candidates))
        {
            var focusState =
                originalFocusState == FocusState.Keyboard
                    ? FocusState.Keyboard
                    : FocusState.Programmatic;
            if (target.Focus(focusState))
                return;
        }
    }

    public static string EntryAutomationName(string originalPath, string newPath) =>
        $"{Path.GetFileName(originalPath)} renamed to {Path.GetFileName(newPath)}";

    public static string RevealAutomationName(string newFileName) =>
        $"Reveal {newFileName} in File Explorer";

    private async void RevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: HistoryEntryViewModel entry })
            await ViewModel.RevealEntryCommand.ExecuteAsync(entry);
    }

    private static bool CanReceiveFocus(Control? control) =>
        control is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible };

    private static string? GetElementName(DependencyObject element) =>
        element switch
        {
            FrameworkElement frameworkElement => frameworkElement.Name,
            Microsoft.UI.Xaml.Documents.TextElement textElement => textElement.Name,
            _ => null
        };

    private static bool IsUsableFocusedElement(DependencyObject? element) =>
        FocusReturnPolicy.IsUsableFocusedElement(
            hasElement: element is not null,
            isControl: element is Control,
            isFrameworkElement: element is FrameworkElement,
            isLoaded: element is FrameworkElement
                { IsLoaded: true },
            isEnabled: element is not Control control ||
                control.IsEnabled,
            isVisible: element is not FrameworkElement frameworkElement ||
                frameworkElement.Visibility == Visibility.Visible);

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
