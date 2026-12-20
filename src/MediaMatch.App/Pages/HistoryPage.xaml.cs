using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace MediaMatch.App.Pages;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers;
    private readonly PageFocusReturn _focusReturn;
    private (PageFocusReturn.Request Request, int SessionIndex)? _pendingRevert;

    public HistoryPage()
    {
        _focusReturn = new(this);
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
            _focusReturn.Cancel();
            _pendingRevert = null;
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
        var request = _focusReturn.Capture();
        await ViewModel.LoadHistoryCommand.ExecuteAsync(null);
        // Repair dropped navigation focus, but leave a usable navigation item
        // or a control the user reached while loading alone.
        _focusReturn.Queue(request, () => HistoryTargets(0, null, showResult: false));
    }

    private async void UndoSelectedSession_Click(
        object sender,
        RoutedEventArgs args)
    {
        if (!ViewModel.RevertSelectedCommand.CanExecute(null))
            return;

        var request = _focusReturn.Capture(UndoSelectedSessionButton);
        _pendingRevert = (request, ViewModel.FilteredSessions.IndexOf(ViewModel.SelectedSession!));
        try
        {
            await ViewModel.RevertSelectedCommand.ExecuteAsync(null);
        }
        finally
        {
            // Cancelling confirmation does not raise RevertCompleted. Never
            // infer success from the preceding attempt's results.
            if (ReferenceEquals(_pendingRevert?.Request, request))
                CompleteRevertFocus(showResult: false);
        }
    }

    private void ViewModel_RevertCompleted(object? sender, EventArgs args) =>
        CompleteRevertFocus(ViewModel.LastRevertSucceeded);

    private void CompleteRevertFocus(bool showResult)
    {
        if (_pendingRevert is not { } pending)
            return;

        _pendingRevert = null;
        // On error, leave a still-focused Revert alone. If displaced, recover
        // before the normal-priority live-region event, not over its speech.
        _focusReturn.Queue(
            pending.Request,
            () => HistoryTargets(pending.SessionIndex, pending.Request.Target, showResult),
            restoreCapturedElement: showResult,
            priority: showResult ? DispatcherQueuePriority.Low : DispatcherQueuePriority.High);
    }

    private IEnumerable<Control> HistoryTargets(
        int previousSessionIndex,
        Control? capturedRevert,
        bool showResult)
    {
        ToggleButton? headerToggle = null;
        if (showResult && ViewModel.HasUndoResults)
        {
            LastUndoResultExpander.ApplyTemplate();
            LastUndoResultExpander.UpdateLayout();
            headerToggle =
                FindDescendant<ToggleButton>(
                    LastUndoResultExpander,
                    toggle => toggle.Name == "ExpanderHeader" && _focusReturn.CanReceiveFocus(toggle)) ??
                FindDescendant<ToggleButton>(
                    LastUndoResultExpander,
                    _focusReturn.CanReceiveFocus);
            if (headerToggle is not null)
            {
                AutomationProperties.SetAutomationId(
                    headerToggle,
                    FocusReturnPolicy.HistoryResultAutomationId);
                headerToggle.UseSystemFocusVisuals = true;
            }
        }

        var sessionIndex = FocusReturnPolicy.SelectHistorySessionIndex(
            HistorySessionList.SelectedIndex >= 0 ? HistorySessionList.SelectedIndex : previousSessionIndex,
            HistorySessionList.Items.Count);
        var sessionHeader = sessionIndex is int index
            ? HistorySessionList.ContainerFromIndex(index) as Control
            : null;
        return FocusReturnPolicy.OrderHistoryTargets(
            showResult,
            _focusReturn.Candidate(headerToggle),
            _focusReturn.Candidate(capturedRevert),
            _focusReturn.Candidate(sessionHeader, "HistorySessionHeader"),
            _focusReturn.Candidate(HistorySessionList),
            _focusReturn.Candidate(UndoSelectedSessionButton),
            _focusReturn.Candidate(HistorySearchBox));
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
