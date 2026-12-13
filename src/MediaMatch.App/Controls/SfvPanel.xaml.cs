using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace MediaMatch.App.Controls;

public sealed partial class SfvPanel : UserControl
{
    public SfvPanelViewModel ViewModel { get; private set; }

    public SfvPanel()
    {
        InitializeComponent();
        ViewModel = new SfvPanelViewModel();
        try
        {
            Bindings.Update();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SfvPanel binding initialization failed");
        }
    }

    public void SetViewModel(SfvPanelViewModel vm)
    {
        ViewModel = vm;
        Bindings.Update();
    }

    // Helpers for conditional visibility in the item template
    public static Visibility IsInProgress(SfvState state) =>
        state == SfvState.InProgress ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsNotInProgress(SfvState state) =>
        state != SfvState.InProgress ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsNeutralState(SfvState state) =>
        state is SfvState.Pending or SfvState.InProgress ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsSuccessState(SfvState state) =>
        state is SfvState.Calculated or SfvState.Match ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsWarningState(SfvState state) =>
        state is SfvState.Mismatch or SfvState.Missing ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsErrorState(SfvState state) =>
        state == SfvState.Failed ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility ShowExpectedHash(SfvState state) =>
        state == SfvState.Mismatch ? Visibility.Visible : Visibility.Collapsed;
}
