using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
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
        Unloaded += (_, _) => _searchRequest++;
    }

    public void SetViewModel(EpisodesPanelViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var selections = vm.CaptureSelections();

        ViewModel = vm;
        Bindings.Update();

        vm.RestoreSelections(selections);
        Bindings.Update();
        vm.RenameHandoffRequested -= OnRenameHandoffRequested;
        vm.RenameHandoffRequested += OnRenameHandoffRequested;
    }

    public void SetLoadedFilesProvider(Func<IReadOnlyList<string>> provider) =>
        ViewModel.SetLoadedFilesProvider(provider);

    public void NotifyLoadedFilesChanged() =>
        ViewModel.NotifyLoadedFilesChanged();

    public static ImageSource? CreateImageSource(string? thumbnailUrl) =>
        ThumbnailUriPolicy.TryCreateHttpUri(thumbnailUrl, out var thumbnailUri)
            ? new BitmapImage
            {
                // A 2:3 poster this high fills the 72 x 96 frame.
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelHeight = 108,
                UriSource = thumbnailUri
            }
            : null;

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
