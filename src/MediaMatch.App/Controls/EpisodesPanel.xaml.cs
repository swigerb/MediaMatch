using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MediaMatch.App.Controls;

public sealed partial class EpisodesPanel : UserControl
{
    private int _searchRequest;

    public EpisodesPanelViewModel ViewModel { get; private set; }

    public event EventHandler<EpisodesRenameHandoffEventArgs>? RenameHandoffRequested;

    public EpisodesPanel()
    {
        ViewModel = new EpisodesPanelViewModel();
        InitializeComponent();
        RegisterPropertyChangedCallback(FontSizeProperty, (_, _) => UpdateColumnWidths());
        Unloaded += (_, _) => _searchRequest++;
    }

    public void SetViewModel(EpisodesPanelViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var selections = vm.CaptureSelections();

        ViewModel.RenameHandoffRequested -= OnRenameHandoffRequested;
        ViewModel = vm;
        Bindings.Update();

        vm.RestoreSelections(selections);
        Bindings.Update();
        vm.RenameHandoffRequested -= OnRenameHandoffRequested;
        vm.RenameHandoffRequested += OnRenameHandoffRequested;
        _ = LoadColumnsAsync(vm);
    }

    private async Task LoadColumnsAsync(EpisodesPanelViewModel vm)
    {
        await vm.LoadEpisodeColumnsAsync();
        if (ReferenceEquals(vm, ViewModel))
            UpdateColumnWidths();
    }

    public void SetLoadedFilesProvider(Func<IReadOnlyList<string>> provider) =>
        ViewModel.SetLoadedFilesProvider(provider);

    public void NotifyLoadedFilesChanged() =>
        ViewModel.NotifyLoadedFilesChanged();

    public static ImageSource? CreateImageSource(string? thumbnailUrl) =>
        ThumbnailUriPolicy.TryCreateHttpUri(thumbnailUrl, out var thumbnailUri)
            ? new BitmapImage
            {
                // Decode just the thumbnail, not the full provider image.
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelHeight = 108,
                UriSource = thumbnailUri
            }
            : null;

    // An Auto column gets measured without a width constraint. Bound secondary
    // controls so long translations can't push the primary text boxes off screen.
    private void SearchToolbar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        SelectorControls.MaxWidth = Math.Max(0, e.NewSize.Width - (Grid.GetRow(SelectorControls) == 0 ? 288 : 24));

    private void FilterToolbar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        FilterOptions.MaxWidth = Math.Max(0, e.NewSize.Width - (Grid.GetRow(FilterOptions) == 0 ? 440 : 24));

    private void CandidateLayout_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        // A recycled item can have a different plot without changing size.
        if (args.NewValue is SeriesCandidate candidate)
            ArrangeCandidate((Grid)sender, candidate);
    }

    private void CandidateLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Grid { DataContext: SeriesCandidate candidate } grid)
            ArrangeCandidate(grid, candidate);
    }

    private void ArrangeCandidate(Grid grid, SeriesCandidate candidate)
    {
        if (grid.ActualWidth <= 0 || grid.FindName("CandidatePlot") is not TextBlock plot ||
            grid.FindName("ProviderLabelText") is not TextBlock label)
            return;

        var sideBySide = candidate.HasPlot && grid.ActualWidth >= FontSize * 54;
        grid.ColumnDefinitions[1].Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(plot, sideBySide ? 1 : 0);
        Grid.SetRow(plot, sideBySide ? 0 : 1);
        plot.Margin = sideBySide ? new Thickness(16, 0, 0, 0) : new Thickness(0, 2, 0, 0);
        label.MaxWidth = grid.ActualWidth * (sideBySide ? 0.2 : 0.4);
    }

    private void EpisodeGridViewport_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateColumnWidths();

    private void UpdateColumnWidths()
    {
        if (EpisodeGridViewport.ActualWidth <= 0)
            return;

        // Reserve the localized label and sort arrow even before sorting. Only
        // title and plot expand; adding optional columns can scroll the table.
        var visible = ViewModel.EpisodeColumns.Where(column => column.IsVisible).ToArray();
        var probe = new TextBlock { FontSize = FontSize };
        var width = SelectionMenu.Width + EpisodeResultsScrollViewer.Padding.Left + EpisodeResultsScrollViewer.Padding.Right;
        foreach (var column in visible)
        {
            probe.Text = column.Label + " ↓";
            probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var ems = column.Key switch
            {
                "Title" or "SeriesName" => 10,
                "Overview" => 14,
                "ProviderId" or "SeriesId" => 8,
                "AirDate" or "Code" => 6,
                _ => 3
            };
            column.Width = Math.Ceiling(Math.Max(probe.DesiredSize.Width, ems * FontSize)) + 20;
            width += column.Width;
        }

        var extra = Math.Max(0, Math.Floor(EpisodeGridViewport.ActualWidth) - width);
        var flexible = visible.Where(column => column.Key is "Title" or "Overview").ToArray();
        foreach (var column in flexible)
            column.Width += extra * (flexible.Length == 1 ? 1 : column.Key == "Title" ? 0.35 : 0.65);
        EpisodeTable.Width = width + extra;
    }

    private void SortEpisodes_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EpisodeColumn column })
            ViewModel.SortByCommand.Execute(column.Key);
    }

    private void ColumnsMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu)
            return;

        menu.Items.Clear();
        var vm = ViewModel;
        var visible = vm.EpisodeColumns.Count(column => column.IsVisible);
        foreach (var column in vm.EpisodeColumns)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = column.Label,
                IsChecked = column.IsVisible,
                IsEnabled = !column.IsVisible || visible > 1
            };
            AutomationProperties.SetName(item, column.Label);
            AutomationProperties.SetAutomationId(item, $"EpisodeColumn{column.Key}");
            item.Click += async (_, _) =>
            {
                await vm.SetColumnVisibleAsync(column.Key, item.IsChecked);
                if (ReferenceEquals(vm, ViewModel))
                    UpdateColumnWidths();
            };
            menu.Items.Add(item);
        }
    }

    private void SelectionMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu)
            return;

        menu.Items.Clear();
        var vm = ViewModel;
        AddAction(UiText.Get("EpisodeSelectAllVisible"), true);
        AddAction(UiText.Get("EpisodeClearVisible"), false);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var season in vm.VisibleEpisodes.GroupBy(row => row.Episode.Season).OrderBy(group => group.Key))
        {
            var select = !season.All(row => row.IsSelected);
            var label = EpisodesPanelViewModel.SeasonLabel(season.Key);
            AddAction(select ? UiText.Format("EpisodeSelectSeason", label) : UiText.Format("EpisodeClearSeason", label),
                select, season.Key);
        }

        void AddAction(string text, bool selected, int? season = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            AutomationProperties.SetName(item, text);
            item.Click += (_, _) => vm.SetVisibleSelection(selected, season);
            menu.Items.Add(item);
        }
    }

    private async void LoadEpisodes_Click(object sender, RoutedEventArgs e)
    {
        var vm = ViewModel;
        var candidate = (sender as Button)?.DataContext as SeriesCandidate;
        if (candidate is null && (!ReferenceEquals(sender, FindEpisodesButton) ||
            string.IsNullOrWhiteSpace(vm.SearchQuery)))
            return;

        var command = candidate is null ? vm.FindCommand : vm.SelectSeriesCommand;
        if (!command.CanExecute(candidate))
            return;

        // Selecting a series removes its button synchronously. Park focus on Find
        // so WinUI doesn't advance into the shell while the episodes load.
        var request = ++_searchRequest;
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if (ReferenceEquals(focused, sender) || ReferenceEquals(focused, EpisodeResultsScrollViewer))
            FindEpisodesButton.Focus(FocusState.Keyboard);

        await command.ExecuteAsync(candidate);
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (request == _searchRequest && ReferenceEquals(vm, ViewModel) && IsLoaded &&
                Visibility == Visibility.Visible && ViewModel.HasEpisodes && !ViewModel.IsSearching &&
                !App.MainWindow.HasOpenModalDialog() &&
                ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), FindEpisodesButton) &&
                !EpisodeResultsScrollViewer.Focus(FocusState.Keyboard))
            {
                App.GetService<ILogger<EpisodesPanel>>().LogWarning("Unable to focus episode results");
            }
        }))
        {
            App.GetService<ILogger<EpisodesPanel>>().LogWarning("Unable to queue episode results focus");
        }
    }

    private void OnRenameHandoffRequested(
        object? sender,
        EpisodesRenameHandoffEventArgs e) =>
        RenameHandoffRequested?.Invoke(this, e);
}
