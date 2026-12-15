using MediaMatch.Application.Metadata;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.macOS.Pages;

public sealed partial class AboutPage : Page
{
    public AboutAttributionModel ViewModel { get; }

    public AboutPage()
    {
        ViewModel = App.GetService<AboutAttributionModel>();
        InitializeComponent();
        DataContext = ViewModel;
    }
}
