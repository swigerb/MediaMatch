using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class SubtitlePanel : UserControl
{
    public SubtitlePanelViewModel ViewModel { get; private set; }

    public SubtitlePanel()
    {
        ViewModel = new SubtitlePanelViewModel();
        InitializeComponent();
    }

    public void SetViewModel(SubtitlePanelViewModel vm)
    {
        ViewModel = vm;
        Bindings.Update();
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
