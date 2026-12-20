using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Pages;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers;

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
                () => ViewModel.StatusMessage,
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
        };
    }

    private async void HistoryPage_Loaded(object sender, RoutedEventArgs e)
    {
        foreach (var observer in _liveRegionObservers)
            observer.Attach();
        await ViewModel.LoadHistoryCommand.ExecuteAsync(null);
    }

    private async void UndoSelectedSession_Click(
        object sender,
        RoutedEventArgs args)
    {
        if (!ViewModel.RevertSelectedCommand.CanExecute(null))
            return;

        using var focus = new CommandFocusReturn(this, UndoSelectedSessionButton);
        var previousIndex = ViewModel.FilteredSessions.IndexOf(ViewModel.SelectedSession!);
        bool? succeeded = null;
        void Completed(object? s, EventArgs e) => succeeded = ViewModel.LastRevertSucceeded;
        ViewModel.RevertCompleted += Completed;
        try
        {
            await ViewModel.RevertSelectedCommand.ExecuteAsync(null);
        }
        finally
        {
            ViewModel.RevertCompleted -= Completed;
        }
        await focus.RestoreAsync(
            () => HistoryTargets(previousIndex, succeeded == true),
            restoreCapturedElement: succeeded == true);
    }

    private IEnumerable<Control?> HistoryTargets(int previousIndex, bool showResult)
    {
        if (showResult && ViewModel.HasUndoResults)
            yield return HistoryRevertResultToggle;

        if (FocusReturnPolicy.SelectHistorySessionIndex(previousIndex, HistorySessionList.Items.Count) is int index)
        {
            HistorySessionList.ScrollIntoView(HistorySessionList.Items[index]);
            HistorySessionList.UpdateLayout();
            yield return HistorySessionList.ContainerFromIndex(index) as Control;
            yield return HistorySessionList;
        }
        yield return UndoSelectedSessionButton;
        yield return HistorySearchBox;
        yield return EmptyHistoryRenameLink;
    }

    private void ReturnToRename_Click(object sender, RoutedEventArgs e) => App.MainWindow.NavigateToHome();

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
