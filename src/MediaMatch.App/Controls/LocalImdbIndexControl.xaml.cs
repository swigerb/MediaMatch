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

    public LocalImdbIndexViewModel ViewModel { get; }

    public LocalImdbIndexControl()
    {
        ViewModel = App.GetService<LocalImdbIndexViewModel>();
        ViewModel.ConfirmTermsAsync = ConfirmTermsAsync;
        ViewModel.ConfirmRemoveAsync = ConfirmRemoveAsync;
        InitializeComponent();
        _viewModelPropertyChangedHandler = ViewModel_PropertyChanged;
        Loaded += LocalImdbIndexControl_Loaded;
        Unloaded += LocalImdbIndexControl_Unloaded;
    }

    private async void LocalImdbIndexControl_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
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

    private void LocalImdbIndexControl_Unloaded(object sender, RoutedEventArgs e) =>
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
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
