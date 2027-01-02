using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Pages;

public sealed partial class AboutPage : Page
{
    public AboutViewModel ViewModel { get; }
    private readonly LiveRegionAnnouncementObserver _copyStatusObserver;

    public AboutPage()
    {
        ViewModel = App.GetService<AboutViewModel>();
        InitializeComponent();
        // Settings cards look up the toolkit's own sizes before the application resources.
        TypeRampResources.AttachTo(this);
        DataContext = ViewModel;
        _copyStatusObserver = new(
            ViewModel,
            nameof(AboutViewModel.CopyStatus),
            () => ViewModel.CopyStatus,
            text => LiveRegionAnnouncer.Raise(CopyStatusText, text));
        Loaded += (_, _) => _copyStatusObserver.Attach();
        Unloaded += (_, _) => _copyStatusObserver.Detach();
    }
}
