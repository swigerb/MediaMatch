using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class FilterPanel : UserControl
{
    public FilterPanelViewModel ViewModel { get; private set; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers = [];

    public event EventHandler? UseLoadedRenameFilesRequested;
    public event EventHandler? SendFilteredFilesRequested;
    public event Action<string>? InspectMediaInfoRequested;

    public FilterPanel()
    {
        ViewModel = new FilterPanelViewModel();
        InitializeComponent();
        Loaded += (_, _) =>
        {
            foreach (var observer in _liveRegionObservers)
                observer.Attach();
        };
        Unloaded += (_, _) =>
        {
            foreach (var observer in _liveRegionObservers)
                observer.Detach();
        };
    }

    public void SetViewModel(FilterPanelViewModel vm)
    {
        foreach (var observer in _liveRegionObservers)
            observer.Detach();
        _liveRegionObservers.Clear();
        ViewModel = vm;
        Bindings.Update();
        _liveRegionObservers.AddRange(
        (LiveRegionAnnouncementObserver[])
        [
            new(
                ViewModel,
                nameof(FilterPanelViewModel.StatusMessage),
                () => ViewModel.StatusMessage,
                text => LiveRegionAnnouncer.Raise(FilterStatusText, text)),
            new(
                ViewModel,
                nameof(FilterPanelViewModel.FileListSummary),
                () => ViewModel.FileListSummary,
                text => LiveRegionAnnouncer.Raise(FilterFileSummaryText, text)),
            new(
                ViewModel,
                nameof(FilterPanelViewModel.DetailMessage),
                () => ViewModel.DetailMessage,
                text => LiveRegionAnnouncer.Raise(FilterDetailMessageText, text))
        ]);
        if (IsLoaded)
        {
            foreach (var observer in _liveRegionObservers)
                observer.Attach();
        }
    }

    public Visibility IsMediaInfoTab =>
        ViewModel.SelectedTabIndex == 4 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility IsNotMediaInfoTab =>
        ViewModel.SelectedTabIndex != 4 ? Visibility.Visible : Visibility.Collapsed;

    private void FileListView_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not null && args.Item is FilterFileItemViewModel file)
            AutomationProperties.SetName(args.ItemContainer, file.AutomationName);
    }

    private void UseRenameFiles_Click(object sender, RoutedEventArgs e) =>
        UseLoadedRenameFilesRequested?.Invoke(this, EventArgs.Empty);

    private void SendFilteredFiles_Click(object sender, RoutedEventArgs e) =>
        SendFilteredFilesRequested?.Invoke(this, EventArgs.Empty);

    private void InspectMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string { Length: > 0 } filePath })
            InspectMediaInfoRequested?.Invoke(filePath);
    }

    private void SetTab0(object sender, RoutedEventArgs e) => SelectTab(0);
    private void SetTab1(object sender, RoutedEventArgs e) => SelectTab(1);
    private void SetTab2(object sender, RoutedEventArgs e) => SelectTab(2);
    private void SetTab3(object sender, RoutedEventArgs e) => SelectTab(3);
    private void SetTab4(object sender, RoutedEventArgs e) => SelectTab(4);

    private void SelectTab(int index)
    {
        if (ViewModel.SelectedTabIndex == index)
            return;

        ViewModel.SelectedTabIndex = index;
        Bindings.Update();
    }
}
