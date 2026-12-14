using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class EpisodesPanel : UserControl
{
    public EpisodesPanelViewModel ViewModel { get; private set; }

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
    }
}
