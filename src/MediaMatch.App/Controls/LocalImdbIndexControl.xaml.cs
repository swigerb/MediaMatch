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
    private readonly PropertyChangingEventHandler _viewModelPropertyChangingHandler;
    private readonly LocalImdbIndexAnnouncementPolicy _announcementPolicy = new();
    private FocusState _cancelFocusWhenBusyEnded = FocusState.Unfocused;

    public LocalImdbIndexViewModel ViewModel { get; }

    public LocalImdbIndexControl()
    {
        ViewModel = App.GetService<LocalImdbIndexViewModel>();
        ViewModel.ConfirmTermsAsync = ConfirmTermsAsync;
        ViewModel.ConfirmRemoveAsync = ConfirmRemoveAsync;
        InitializeComponent();
        _viewModelPropertyChangedHandler = ViewModel_PropertyChanged;
        _viewModelPropertyChangingHandler = ViewModel_PropertyChanging;
        Loaded += LocalImdbIndexControl_Loaded;
        Unloaded += LocalImdbIndexControl_Unloaded;
    }

    private async void LocalImdbIndexControl_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        ViewModel.PropertyChanging -= _viewModelPropertyChangingHandler;
        ViewModel.PropertyChanging += _viewModelPropertyChangingHandler;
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
        ViewModel.PropertyChanging -= _viewModelPropertyChangingHandler;
    }

    // Cancel collapses when the operation ends. Capture its focus first so focus stays in this card
    // instead of jumping to the next control on the Settings page.
    private void ViewModel_PropertyChanging(object? sender, PropertyChangingEventArgs e)
    {
        if (e.PropertyName == nameof(LocalImdbIndexViewModel.IsBusy) && ViewModel.IsBusy)
            _cancelFocusWhenBusyEnded = LocalImdbCancelButton.FocusState;
    }

    private void RestoreFocusAfterBusy()
    {
        var focusState = _cancelFocusWhenBusyEnded;
        _cancelFocusWhenBusyEnded = FocusState.Unfocused;
        if (focusState == FocusState.Unfocused)
            return;

        // Wait for the download command to re-enable its button before moving focus to it.
        DispatcherQueue.TryEnqueue(() => LocalImdbDownloadButton.Focus(
            focusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic));
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalImdbIndexViewModel.IsBusy) && !ViewModel.IsBusy)
            RestoreFocusAfterBusy();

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
        else if (target == LocalImdbIndexLiveRegion.Status)
        {
            LiveRegionAnnouncer.Raise(
                LocalImdbIndexStatus,
                ViewModel.StatusText);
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
