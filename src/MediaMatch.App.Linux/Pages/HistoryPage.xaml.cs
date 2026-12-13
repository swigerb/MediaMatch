using MediaMatch.Core.Services;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Linux.Pages;

/// <summary>
/// History page showing past rename operations with undo support.
/// </summary>
public sealed partial class HistoryPage : Page
{
    public HistoryPage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
            HistoryList.ItemsSource = await App.GetService<IUndoService>().GetJournalAsync();
    }
}
