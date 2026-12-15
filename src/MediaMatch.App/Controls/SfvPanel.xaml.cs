using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class SfvPanel : UserControl
{
    public SfvPanelViewModel ViewModel { get; private set; }

    public event Action<string>? InspectMediaInfoRequested;

    public SfvPanel()
    {
        ViewModel = new SfvPanelViewModel();
        InitializeComponent();
    }

    public void SetViewModel(SfvPanelViewModel vm)
    {
        ViewModel = vm;
        Bindings.Update();
    }

    // Helpers for conditional visibility in the item template
    public static Visibility BoolToVisibility(bool isVisible) =>
        isVisible ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsInProgress(SfvState state) =>
        state == SfvState.InProgress ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsNotInProgress(SfvState state) =>
        state != SfvState.InProgress ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsNeutralState(SfvState state) =>
        state is SfvState.Pending or SfvState.InProgress or SfvState.Calculated
            ? Visibility.Visible
            : Visibility.Collapsed;

    public static Visibility IsSuccessState(SfvState state) =>
        state == SfvState.Match ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsWarningState(SfvState state) =>
        state == SfvState.Missing ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsErrorState(SfvState state) =>
        state is SfvState.Mismatch or SfvState.Failed ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility ShowExpectedHash(SfvState state) =>
        state == SfvState.Mismatch ? Visibility.Visible : Visibility.Collapsed;

    private void InspectMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string { Length: > 0 } filePath })
            InspectMediaInfoRequested?.Invoke(filePath);
    }
}
