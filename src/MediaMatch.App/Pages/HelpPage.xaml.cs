using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace MediaMatch.App.Pages;

public sealed partial class HelpPage : Page
{
    public HelpViewModel ViewModel { get; } = App.GetService<HelpViewModel>();

    public HelpPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(HelpViewModel.Results))
                return;

            var empty = ViewModel.Results.Count == 0;
            EmptyResults.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ArticlesScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            if (empty)
                LiveRegionAnnouncer.Raise(EmptyResults, EmptyResults.Text);
            else
                ArticlesScroll.ChangeView(null, 0, null, disableAnimation: true);
        };
    }

    private void HighlightMatches(object sender, RoutedEventArgs args)
    {
        var text = (TextBlock)sender;
        var ranges = text.TextHighlighters[0].Ranges;
        ranges.Clear();
        foreach (var (start, length) in HelpViewModel.Matches(text.Text, ViewModel.Query))
            ranges.Add(new TextRange { StartIndex = start, Length = length });
    }

    private void StartWalkthrough_Click(object sender, RoutedEventArgs args) =>
        App.MainWindow.StartWalkthrough();
}
