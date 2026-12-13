using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for selecting among opportunistic match candidates.
/// </summary>
public sealed partial class MatchSelectionDialog : ContentDialog
{
    public MatchSelectionViewModel ViewModel { get; }

    public MatchSelectionDialog(MatchSelectionViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        SuggestionsList.Visibility = ViewModel.IsProviderIdOnly
            ? Visibility.Collapsed
            : Visibility.Visible;
        ProviderIdMediaType.Visibility = ViewModel.RequiresMediaTypeSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
        Opened += MatchSelectionDialog_Opened;
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (ViewModel.TryCreateSelection(out _))
            return;

        args.Cancel = true;
        if (ViewModel.RequiresMediaTypeSelection &&
            string.IsNullOrWhiteSpace(ViewModel.SelectedMediaTypeName))
        {
            ProviderIdMediaType.Focus(FocusState.Programmatic);
        }
        else if (string.IsNullOrWhiteSpace(ViewModel.SelectedProviderName))
        {
            ProviderIdDatasource.Focus(FocusState.Programmatic);
        }
        else
        {
            ProviderIdInput.Focus(FocusState.Programmatic);
        }
    }

    private void MatchSelectionDialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (ViewModel.IsProviderIdOnly)
        {
            if (ViewModel.RequiresMediaTypeSelection)
                ProviderIdMediaType.Focus(FocusState.Programmatic);
            else if (ViewModel.ProviderNames.Count != 1)
                ProviderIdDatasource.Focus(FocusState.Programmatic);
            else
                ProviderIdInput.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.Suggestions.Count > 0)
        {
            SuggestionsList.Focus(FocusState.Programmatic);
        }
    }

    private void SuggestionsList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        if (SuggestionsList.SelectedItem is MatchSuggestionItem item)
            ViewModel.SelectCandidate(item.Suggestion);
    }

    private void ProviderIdTextBox_TextChanged(object sender, TextChangedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(((TextBox)sender).Text))
            SuggestionsList.SelectedItem = null;
    }

    private void ProviderIdDatasource_SelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        if (ViewModel.SelectedMatch is null)
            SuggestionsList.SelectedItem = null;
    }

    public bool HasValidationMessage(string message) =>
        !string.IsNullOrWhiteSpace(message);
}
