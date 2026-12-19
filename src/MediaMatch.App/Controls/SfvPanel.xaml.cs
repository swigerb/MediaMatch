using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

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
        if (sender is not MenuFlyoutItem { Tag: SfvFileItemViewModel { CanCopyHash: true } file })
            return;

        try
        {
            var package = new DataPackage();
            package.SetText(file.HashValue);
            Clipboard.SetContent(package);
            ViewModel.StatusMessage = $"Copied hash for {file.FileName}.";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            ViewModel.StatusMessage = "Could not copy the hash. Check the clipboard and try again.";
        }
    }

    private async void RevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: SfvFileItemViewModel file })
            return;

        try
        {
            var item = await StorageFile.GetFileFromPathAsync(file.FilePath);
            var folder = await item.GetParentAsync();
            var options = new FolderLauncherOptions();
            options.ItemsToSelect.Add(item);
            if (folder is null || !await Launcher.LaunchFolderAsync(folder, options))
                ViewModel.StatusMessage = "Could not open the file location in File Explorer.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            ViewModel.StatusMessage = $"Cannot reveal {file.FileName}. Check that the file is accessible.";
        }
    }

    private void RemoveFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: SfvFileItemViewModel file })
            ViewModel.RemoveFile(file);
    }
}
