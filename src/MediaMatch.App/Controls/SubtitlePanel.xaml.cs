using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
                text => LiveRegionAnnouncer.Raise(SubtitleDownloadHint, text)),
            new(
                ViewModel,
                nameof(SubtitlePanelViewModel.StatusMessage),
                () => ViewModel.HasDownloadSummary
                    ? ViewModel.StatusMessage
                    : string.Empty,
                text => LiveRegionAnnouncer.Raise(
                    SubtitleDownloadSummaryInfoBar,
                    text))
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

    public static Visibility ShowStatusMessage(bool hasDownloadSummary) =>
        hasDownloadSummary ? Visibility.Collapsed : Visibility.Visible;
}
