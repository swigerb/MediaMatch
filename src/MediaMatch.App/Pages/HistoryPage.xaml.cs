using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Pages;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers;
    private readonly HistoryResultAnnouncement _resultAnnouncement = new();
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
                OnRevertSummaryChanged),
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
            OnRevertSummaryChanged(string.Empty);
            foreach (var observer in _liveRegionObservers)
                observer.Detach();
            ViewModel.RevertCompleted -= ViewModel_RevertCompleted;
        };
    }

    private void OnRevertSummaryChanged(string text)
    {
        StopWaitingForSummary();
        _resultAnnouncement.Update(text);
        if (!TryQueueSummary())
        {
            // The first result reveals a previously collapsed subtree. Its binding,
            // load and initial layout need not finish in the same notification.
            LastUndoSummaryText.Loaded += OnSummaryLayoutChanged;
            LastUndoSummaryText.LayoutUpdated += OnSummaryLayoutChanged;
        }
    }

    private void OnSummaryLayoutChanged(object? sender, object args)
    {
        if (TryQueueSummary())
            StopWaitingForSummary();
    }

    private void StopWaitingForSummary()
    {
        LastUndoSummaryText.Loaded -= OnSummaryLayoutChanged;
        LastUndoSummaryText.LayoutUpdated -= OnSummaryLayoutChanged;
    }

    private bool TryQueueSummary() => _resultAnnouncement.TryQueue(
        RevertResultPanel.Visibility == Visibility.Visible &&
            LastUndoSummaryText is { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 },
        LastUndoSummaryText.Text,
        () => FrameworkElementAutomationPeer.FromElement(LastUndoSummaryText)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(LastUndoSummaryText),
        QueueSummary);

    private void QueueSummary(string text, Func<AutomationPeer?> currentPeer) =>
        LiveRegionAnnouncer.Raise(LastUndoSummaryText, text, () =>
            IsLoaded && ReferenceEquals(Frame?.Content, this) && ViewModel.HasUndoResults &&
            ViewModel.LastUndoSummary == text && LastUndoSummaryText.Text == text
                ? currentPeer()
                : null);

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
        var sessionIndex = FocusReturnPolicy.SelectHistorySessionIndex(
            HistorySessionList.SelectedIndex >= 0 ? HistorySessionList.SelectedIndex : previousSessionIndex,
            HistorySessionList.Items.Count);
        var sessionHeader = sessionIndex is int index
            ? HistorySessionList.ContainerFromIndex(index) as Control
            : null;
        return FocusReturnPolicy.OrderHistoryTargets(
            showResult,
            _focusReturn.Candidate(ViewModel.HasUndoResults ? HistoryRevertResultToggle : null),
            _focusReturn.Candidate(capturedRevert),
            _focusReturn.Candidate(sessionHeader, "HistorySessionHeader"),
            _focusReturn.Candidate(HistorySessionList),
            _focusReturn.Candidate(UndoSelectedSessionButton),
            _focusReturn.Candidate(ViewModel.IsEmpty ? EmptyHistoryRenameLink : HistorySearchBox));
    }

    private void ReturnToRename_Click(object sender, RoutedEventArgs args) => App.MainWindow.NavigateToHome();

    public static string ResultChevron(bool? expanded) => expanded == true ? "\uE70E" : "\uE70D";

    public static string EntryAutomationName(string originalPath, string newPath) =>
        $"{Path.GetFileName(originalPath)} renamed to {Path.GetFileName(newPath)}";

    public static string RevealAutomationName(string newFileName) =>
        $"Reveal {newFileName} in File Explorer";

    private async void RevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: HistoryEntryViewModel entry })
            await ViewModel.RevealEntryCommand.ExecuteAsync(entry);
    }
}
