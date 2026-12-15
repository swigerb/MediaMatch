using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace MediaMatch.App.Controls;

public sealed partial class ListPanel : UserControl
{
    public ListPanelViewModel ViewModel { get; private set; }

    public event EventHandler<ListRenameHandoffEventArgs>? RenameHandoffRequested;

    public ListPanel()
    {
        InitializeComponent();
        ViewModel = new ListPanelViewModel();
        try
        {
            Bindings.Update();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "ListPanel binding initialization failed");
        }
    }

    public void SetViewModel(ListPanelViewModel vm)
    {
        if (ViewModel is not null)
            ViewModel.RenameHandoffRequested -= OnRenameHandoffRequested;
        ViewModel = vm;
        Bindings.Update();
        ViewModel.RenameHandoffRequested += OnRenameHandoffRequested;
    }

    public static bool Not(bool value) => !value;

    public static Microsoft.UI.Xaml.Visibility BoolToVisibility(bool value) =>
        value ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    private void OnRenameHandoffRequested(
        object? sender,
        ListRenameHandoffEventArgs e) =>
        RenameHandoffRequested?.Invoke(this, e);
}
