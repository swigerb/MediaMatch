using MediaMatch.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for selecting among opportunistic match candidates.
/// </summary>
public sealed partial class MatchSelectionDialog : ContentDialog
{
    public MatchSelectionViewModel ViewModel { get; }
    private readonly LiveRegionAnnouncementObserver _validationObserver;

    public MatchSelectionDialog(MatchSelectionViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        _validationObserver = new(
            ViewModel,
            nameof(MatchSelectionViewModel.ValidationMessage),
            () => ViewModel.ValidationMessage,
            text => LiveRegionAnnouncer.Raise(
                ProviderIdValidationInfoBar,
                text));

        SuggestionsList.Visibility = ViewModel.IsProviderIdOnly
            ? Visibility.Collapsed
            : Visibility.Visible;
        ProviderIdMediaType.Visibility = ViewModel.RequiresMediaTypeSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
        Opened += MatchSelectionDialog_Opened;
        Loaded += (_, _) => _validationObserver.Attach();
        Closed += (_, _) => _validationObserver.Detach();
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

    public InputScope CreateProviderIdInputScope(bool usesStringProviderId)
    {
        var scope = new InputScope();
        scope.Names.Add(new InputScopeName
        {
            NameValue = usesStringProviderId
                ? InputScopeNameValue.Text
                : InputScopeNameValue.Number
        });
        return scope;
    }

    public bool HasValidationMessage(string message) =>
        !string.IsNullOrWhiteSpace(message);

    public static Visibility BoolToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility BoolToVisibilityInverse(bool value) =>
        value ? Visibility.Collapsed : Visibility.Visible;

    public Visibility HasProviderSearch(Uri? uri) =>
        BoolToVisibility(uri is not null);

    public static ImageSource? CreateImageSource(string? artworkUrl) =>
        Uri.TryCreate(artworkUrl, UriKind.Absolute, out var artworkUri)
            ? new BitmapImage(artworkUri)
            : null;
}
