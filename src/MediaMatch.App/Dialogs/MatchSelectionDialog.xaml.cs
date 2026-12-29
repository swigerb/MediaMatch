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
    public bool WasConfirmedFromList { get; private set; }

    public MatchSelectionDialog(MatchSelectionViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        SuggestionsList.Visibility = ViewModel.IsProviderIdOnly
            ? Visibility.Collapsed
            : Visibility.Visible;
        ProviderIdOverride.IsExpanded = ViewModel.IsProviderIdOnly;
        ManualSearchPanel.Visibility = ViewModel.IsProviderIdOnly
            ? Visibility.Collapsed
            : Visibility.Visible;
        ProviderIdMediaType.Visibility = ViewModel.RequiresMediaTypeSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
        Opened += MatchSelectionDialog_Opened;
        Closed += MatchSelectionDialog_Closed;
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
            ProviderIdOverride.IsExpanded = true;
            ProviderIdDatasource.Focus(FocusState.Programmatic);
        }
        else
        {
            ProviderIdOverride.IsExpanded = true;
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
        else
        {
            ManualSearchInput.Focus(FocusState.Programmatic);
        }
    }

    private void MatchSelectionDialog_Closed(
        ContentDialog sender,
        ContentDialogClosedEventArgs args) =>
        ViewModel.CancelManualSearch();

    private void SuggestionsList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        if (args.AddedItems.Count > 0 && args.AddedItems[0] is MatchSuggestionItem item)
            ViewModel.SelectCandidate(item.Suggestion);
        else
            ViewModel.SelectedMatch = null;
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

    private void ArtworkImage_Failed(object sender, ExceptionRoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: MatchSuggestionItem item })
            item.MarkArtworkFailed();
    }

    private async void ManualSearch_Click(object sender, RoutedEventArgs args) =>
        await RunManualSearchAsync();

    private async void ManualSearchInput_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != Windows.System.VirtualKey.Enter || !ViewModel.CanSearch)
            return;

        args.Handled = true;
        await RunManualSearchAsync();
    }

    private async Task RunManualSearchAsync()
    {
        var search = ViewModel.SearchAsync();
        LiveRegionAnnouncer.Raise(
            ManualSearchStatusText,
            UiText.Format("ReviewSearchingAnnouncement", ViewModel.ManualSearchQuery.Trim()));
        if (!await search)
            return;
        LiveRegionAnnouncer.Raise(
            ManualSearchStatusText,
            ViewModel.SearchStatus);
        if (ViewModel.Suggestions.Count > 0)
            SuggestionsList.Focus(FocusState.Programmatic);
        else
            ManualSearchInput.Focus(FocusState.Programmatic);
    }

    private void SuggestionsList_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != Windows.System.VirtualKey.Enter ||
            SuggestionsList.SelectedItem is not MatchSuggestionItem item)
            return;

        args.Handled = true;
        ConfirmCandidate(item);
    }

    private void SuggestionsList_DoubleTapped(
        object sender,
        DoubleTappedRoutedEventArgs args)
    {
        if (!TryGetDoubleTappedSuggestion(
                args.OriginalSource as DependencyObject,
                out var item))
            return;

        args.Handled = true;
        ConfirmCandidate(item);
    }

    private void ConfirmCandidate(MatchSuggestionItem item)
    {
        if (WasConfirmedFromList)
            return;

        ViewModel.SelectCandidate(item.Suggestion);
        if (ViewModel.TryCreateSelection(out _))
        {
            WasConfirmedFromList = true;
            Hide();
        }
    }

    private static bool TryGetDoubleTappedSuggestion(
        DependencyObject? source,
        out MatchSuggestionItem suggestion)
    {
        suggestion = null!;
        for (var element = source; element is not null; element =
                 VisualTreeHelper.GetParent(element))
        {
            if (element is ListViewItem { Content: MatchSuggestionItem item })
            {
                suggestion = item;
                return true;
            }
        }
        return false;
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

    public Visibility HasText(string? value) =>
        BoolToVisibility(!string.IsNullOrWhiteSpace(value));

    public static Visibility BoolToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility BoolToVisibilityInverse(bool value) =>
        value ? Visibility.Collapsed : Visibility.Visible;

    public Visibility HasProviderSearch(Uri? uri) =>
        BoolToVisibility(uri is not null);

    public static ImageSource? CreateImageSource(string? artworkUrl) =>
        ThumbnailUriPolicy.TryCreateHttpUri(artworkUrl, out var artworkUri)
            ? new BitmapImage
            {
                // A 2:3 poster this high fills the 60 x 80 frame.
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelHeight = 90,
                UriSource = artworkUri
            }
            : null;
}
