using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace MediaMatch.App.Controls;

public sealed partial class SfvPanel : UserControl
{
    public SfvPanelViewModel ViewModel { get; private set; }
    private LiveRegionAnnouncementObserver? _statusObserver;

    public SfvPanel()
    {
        ViewModel = new SfvPanelViewModel();
        InitializeComponent();
        Loaded += (_, _) => _statusObserver?.Attach();
        Unloaded += (_, _) => _statusObserver?.Detach();
    }

    public void SetViewModel(SfvPanelViewModel vm)
    {
        ViewModel = vm;
        Bindings.Update();
        _statusObserver?.Detach();
        _statusObserver = new(
            ViewModel,
            nameof(SfvPanelViewModel.StatusMessage),
            () => ViewModel.StatusMessage,
            text => LiveRegionAnnouncer.Raise(SfvStatusText, text));
        if (IsLoaded)
            _statusObserver.Attach();
    }

    // Helpers for conditional visibility in the item template
    public static Visibility BoolToVisibility(bool isVisible) =>
        isVisible ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsInProgress(SfvState state) =>
        state == SfvState.InProgress ? Visibility.Visible : Visibility.Collapsed;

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

    private void CopyHash_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: SfvFileItemViewModel file })
            ViewModel.CopyHash(file, hash =>
            {
                var package = new DataPackage();
                package.SetText(hash);
                Clipboard.SetContent(package);
            });
    }

    private async void RevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: SfvFileItemViewModel file })
            await ViewModel.RevealFileAsync(file, FileExplorerService.RevealAsync);
    }

    private void RemoveFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: SfvFileItemViewModel file })
            ViewModel.RemoveFile(file);
    }
}
