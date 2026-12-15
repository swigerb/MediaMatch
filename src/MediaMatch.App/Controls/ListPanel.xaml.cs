using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace MediaMatch.App.Controls;

public sealed partial class ListPanel : UserControl
{
    public ListPanelViewModel ViewModel { get; private set; }

    public event Action<string>? InspectMediaInfoRequested;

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
        ViewModel = vm;
        Bindings.Update();
    }

    public static bool Not(bool value) => !value;

    private void InspectMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string { Length: > 0 } filePath })
            InspectMediaInfoRequested?.Invoke(filePath);
    }
}
