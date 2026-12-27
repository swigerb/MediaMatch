using System.ComponentModel;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class LocalImdbIndexControl : UserControl
{
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly LocalImdbIndexAnnouncementPolicy _announcementPolicy = new();
    private FocusState _cancelFocusToReturn = FocusState.Unfocused;

    public LocalImdbIndexViewModel ViewModel { get; }

    public LocalImdbIndexControl()
    {
        ViewModel = App.GetService<LocalImdbIndexViewModel>();
        ViewModel.ConfirmTermsAsync = ConfirmTermsAsync;
        ViewModel.ConfirmRemoveAsync = ConfirmRemoveAsync;
        InitializeComponent();
        _viewModelPropertyChangedHandler = ViewModel_PropertyChanged;
        LocalImdbDownloadButton.IsEnabledChanged += (_, _) => ReturnFocusFromCancel();
        Loaded += LocalImdbIndexControl_Loaded;
        Unloaded += LocalImdbIndexControl_Unloaded;
    }

    private async void LocalImdbIndexControl_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        LocalImdbCancelButton.Visibility = ViewModel.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        LocalImdbCancelConfirmation.Visibility =
            ViewModel.IsConfirmingCancel ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            await ViewModel.LoadAsync();
        }
        catch (Exception)
        {
            ViewModel.SetError(
                UiText.Get("ConfigIndexStatusFailed"),
                needsRepair: true);
        }
    }

    private void LocalImdbIndexControl_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        _cancelFocusToReturn = FocusState.Unfocused;
    }

    // Cancel is shown only while busy, and it is the card's only enabled action then. Move focus
    // between Cancel and Download directly so it never falls through to the next control on the page.
    private void UpdateCancelButton()
    {
        if (ViewModel.IsBusy)
        {
            _cancelFocusToReturn = FocusState.Unfocused;
            LocalImdbCancelButton.Visibility = Visibility.Visible;
            // Download or Remove started this operation and is disabled next. Hand its focus to Cancel
            // first; the queued attempt covers focus that hasn't returned from the dialog yet.
            var invokerFocus = LocalImdbDownloadButton.FocusState != FocusState.Unfocused
                ? LocalImdbDownloadButton.FocusState
                : LocalImdbRemoveButton.FocusState;
            if (invokerFocus != FocusState.Unfocused)
            {
                LocalImdbCancelButton.Focus(invokerFocus == FocusState.Keyboard
                    ? FocusState.Keyboard
                    : FocusState.Programmatic);
            }
            if (LocalImdbCancelButton.FocusState != FocusState.Unfocused)
                return;

            DispatcherQueue.TryEnqueue(() =>
            {
                if (ViewModel.IsBusy && LocalImdbCancelButton.FocusState == FocusState.Unfocused)
                    LocalImdbCancelButton.Focus(FocusState.Programmatic);
            });
            return;
        }

        _cancelFocusToReturn = LocalImdbCancelButton.FocusState;
        if (_cancelFocusToReturn == FocusState.Unfocused)
        {
            LocalImdbCancelButton.Visibility = Visibility.Collapsed;
            return;
        }

        // Keep the focused Cancel visible until the download command re-enables its button.
        if (!DispatcherQueue.TryEnqueue(ReturnFocusFromCancel))
            ReturnFocusFromCancel();
    }

    private void ReturnFocusFromCancel()
    {
        if (_cancelFocusToReturn == FocusState.Unfocused ||
            ViewModel.IsBusy ||
            !LocalImdbDownloadButton.IsEnabled)
        {
            return;
        }

        var focusState = _cancelFocusToReturn == FocusState.Keyboard
            ? FocusState.Keyboard
            : FocusState.Programmatic;
        _cancelFocusToReturn = FocusState.Unfocused;
        LocalImdbDownloadButton.Focus(focusState);
        LocalImdbCancelButton.Visibility = Visibility.Collapsed;
    }

    // The question opens on its safe answer and hands focus back to Cancel, which stays visible
    // until the update ends, so focus never falls out of the card.
    private void UpdateCancelConfirmation()
    {
        if (ViewModel.IsConfirmingCancel)
        {
            LocalImdbCancelConfirmation.Visibility = Visibility.Visible;
            LiveRegionAnnouncer.Raise(LocalImdbCancelPrompt, ViewModel.CancelPromptText);
            LocalImdbKeepButton.Focus(LocalImdbCancelButton.FocusState == FocusState.Keyboard
                ? FocusState.Keyboard
                : FocusState.Programmatic);
            return;
        }

        var answerFocus = LocalImdbKeepButton.FocusState != FocusState.Unfocused
            ? LocalImdbKeepButton.FocusState
            : LocalImdbStopButton.FocusState;
        if (answerFocus != FocusState.Unfocused)
        {
            LocalImdbCancelButton.Focus(answerFocus == FocusState.Keyboard
                ? FocusState.Keyboard
                : FocusState.Programmatic);
        }
        LocalImdbCancelConfirmation.Visibility = Visibility.Collapsed;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalImdbIndexViewModel.IsConfirmingCancel))
            UpdateCancelConfirmation();
        if (e.PropertyName == nameof(LocalImdbIndexViewModel.IsBusy))
            UpdateCancelButton();

        var target = _announcementPolicy.Decide(
            e.PropertyName,
            ViewModel.DownloadPercent,
            ViewModel.DownloadText,
            ViewModel.IndexStage,
            ViewModel.ErrorText);
        if (target == LocalImdbIndexLiveRegion.Download)
        {
            LiveRegionAnnouncer.Raise(
                LocalImdbDownloadProgressText,
                ViewModel.DownloadText);
        }
        else if (target == LocalImdbIndexLiveRegion.Index)
        {
            LiveRegionAnnouncer.Raise(
                LocalImdbIndexProgressText,
                ViewModel.IndexText);
        }
        else if (target == LocalImdbIndexLiveRegion.Status && !ViewModel.IsBusy ||
                 e.PropertyName == nameof(LocalImdbIndexViewModel.IsBusy) && !ViewModel.IsBusy && !ViewModel.HasError)
        {
            // While an operation runs the progress regions speak; its result is read once, at the end.
            LiveRegionAnnouncer.Raise(
                LocalImdbIndexStatus,
                ViewModel.CardStatusText);
        }
    }

    private async Task<bool> ConfirmTermsAsync()
    {
        var dialog = new ContentDialog
        {
            Title = UiText.Get("ConfigImdbTerms"),
            Content = new TextBlock
            {
                Text = AboutViewModel.LocalizeAttribution(LocalImdbIndexTerms.Notice),
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap
            },
            PrimaryButtonText = UiText.Get("ConfigAcceptDownload"),
            CloseButtonText = UiText.Get("ConfigCancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await App.GetService<IDialogService>().ShowAsync(dialog);
        return result == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmRemoveAsync()
    {
        var dialog = new ContentDialog
        {
            Title = UiText.Get("ConfigRemoveIndex"),
            Content = UiText.Get("ConfigRemoveIndexDetail"),
            PrimaryButtonText = UiText.Get("ConfigRemove"),
            CloseButtonText = UiText.Get("ConfigCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        var result = await App.GetService<IDialogService>().ShowAsync(dialog);
        return result == ContentDialogResult.Primary;
    }
}
