using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Pages;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; }

    public HistoryPage()
    {
        ViewModel = App.GetService<HistoryViewModel>();
        DataContext = ViewModel;
        InitializeComponent();

        Loaded += async (_, _) => await ViewModel.LoadHistoryCommand.ExecuteAsync(null);
    }

    public static string EntryAutomationName(string originalPath, string newPath) =>
        $"{Path.GetFileName(originalPath)} renamed to {Path.GetFileName(newPath)}";

    public static string RevealAutomationName(string newFileName) =>
        $"Reveal {newFileName} in File Explorer";

    private async void RevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: HistoryEntryViewModel entry })
            await ViewModel.RevealEntryCommand.ExecuteAsync(entry);
    }
}
