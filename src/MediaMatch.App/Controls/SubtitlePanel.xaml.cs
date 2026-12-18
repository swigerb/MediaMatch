using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace MediaMatch.App.Controls;

public sealed partial class SubtitlePanel : UserControl
{
    public SubtitlePanelViewModel ViewModel { get; private set; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers = [];

    public SubtitlePanel()
    {
        ViewModel = new SubtitlePanelViewModel();
        InitializeComponent();
        Loaded += (_, _) =>
        {
            foreach (var observer in _liveRegionObservers)
                observer.Attach();
        };
        Unloaded += (_, _) =>
        {
            foreach (var observer in _liveRegionObservers)
                observer.Detach();
        };
    }

    public void SetViewModel(SubtitlePanelViewModel vm)
    {
        foreach (var observer in _liveRegionObservers)
            observer.Detach();
        _liveRegionObservers.Clear();
        ViewModel = vm;
        Bindings.Update();
        _liveRegionObservers.AddRange(
        (LiveRegionAnnouncementObserver[])
        [
            new(
                ViewModel,
                nameof(SubtitlePanelViewModel.DownloadHint),
                () => ViewModel.DownloadHint,
                text => LiveRegionAnnouncer.Raise(SubtitleDownloadHint, text))
        ]);
        if (IsLoaded)
        {
            foreach (var observer in _liveRegionObservers)
                observer.Attach();
        }
    }

    public static InfoBarSeverity GetSummarySeverity(SubtitleDownloadSummary summary) =>
        summary switch
        {
            SubtitleDownloadSummary.Success => InfoBarSeverity.Success,
            SubtitleDownloadSummary.Warning => InfoBarSeverity.Warning,
            SubtitleDownloadSummary.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };

    public static Visibility ShowDownloadHint(bool canDownload) =>
        canDownload ? Visibility.Collapsed : Visibility.Visible;

    private void SubtitlePanel_DragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        e.Handled = true;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Drop video to search subtitles";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void SubtitlePanel_Drop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
                return;

            try
            {
                var paths = (await e.DataView.GetStorageItemsAsync())
                    .Select(item => item.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToArray();
                await ViewModel.LoadDroppedVideosAsync(paths);
            }
            catch (Exception ex)
            {
                ViewModel.ReportDroppedItemsError(ex);
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
