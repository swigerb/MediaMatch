using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class EpisodesPanel : UserControl
{
    public EpisodesPanelViewModel ViewModel { get; private set; }

    public event EventHandler<EpisodesRenameHandoffEventArgs>? RenameHandoffRequested;

    public EpisodesPanel()
    {
        ViewModel = new EpisodesPanelViewModel();
        InitializeComponent();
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

    private async void Candidate_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SeriesCandidate candidate })
            await ViewModel.SelectSeriesCommand.ExecuteAsync(candidate);
    }

    private void OnRenameHandoffRequested(
        object? sender,
        EpisodesRenameHandoffEventArgs e) =>
        RenameHandoffRequested?.Invoke(this, e);
}
