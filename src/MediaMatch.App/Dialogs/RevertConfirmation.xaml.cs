using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Dialogs;

public sealed partial class RevertConfirmation : UserControl
{
    public string FilesLabel => UiText.Get("ReviewFilesToRevert");

    public RevertConfirmation(string prompt, IReadOnlyList<HistoryEntryViewModel> entries, string scope = "")
    {
        InitializeComponent();
        Prompt.Text = prompt;
        Effects.Text = HistoryViewModel.FormatRevertEffects(entries);
        Scope.Text = scope;
        Files.ItemsSource = entries;
    }

    private void Files_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is HistoryEntryViewModel entry)
        {
            AutomationProperties.SetName(args.ItemContainer, entry.ConfirmationAccessibleName);
            AutomationProperties.SetHelpText(args.ItemContainer, entry.FullPathTooltip);
        }
    }
}
