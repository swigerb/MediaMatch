using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace MediaMatch.App.Controls;

public sealed partial class ListPanel : UserControl
{
    public ListPanelViewModel ViewModel { get; private set; }

    public event Action<string>? InspectMediaInfoRequested;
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

    private void InspectMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string { Length: > 0 } filePath })
            InspectMediaInfoRequested?.Invoke(filePath);
    }

    public static Visibility BoolToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    private void OnRenameHandoffRequested(
        object? sender,
        ListRenameHandoffEventArgs e) =>
        RenameHandoffRequested?.Invoke(this, e);
}
