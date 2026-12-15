using System.ComponentModel;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
        catch (Exception ex)
        {
            ViewModel.SetError($"The local index status could not be read: {ex.Message}");
        }
    }

    private void LocalImdbIndexControl_Unloaded(object sender, RoutedEventArgs e) =>
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var target = _announcementPolicy.Decide(
            e.PropertyName,
            ViewModel.ProgressPhase,
            ViewModel.ProgressPercent,
            ViewModel.ProgressText,
            ViewModel.ErrorText);
        var liveRegion = target switch
        {
            LocalImdbIndexLiveRegion.Status => LocalImdbIndexStatus,
            LocalImdbIndexLiveRegion.Progress => LocalImdbIndexProgressText,
            LocalImdbIndexLiveRegion.Error => LocalImdbIndexError,
            _ => (FrameworkElement?)null
        };

        if (target == LocalImdbIndexLiveRegion.Progress)
        {
            AutomationProperties.SetName(
                LocalImdbIndexProgressText,
                ViewModel.ProgressText);
        }

        if (liveRegion is not null)
        {
            LiveRegionAnnouncer.Raise(
                liveRegion,
                target switch
                {
                    LocalImdbIndexLiveRegion.Progress => ViewModel.ProgressText,
                    LocalImdbIndexLiveRegion.Error => ViewModel.ErrorText,
                    _ => ViewModel.StatusText
                });
        }
    }

    private async Task<bool> ConfirmTermsAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "Use the local IMDb dataset?",
            Content = new TextBlock
            {
                Text = LocalImdbIndexTerms.Notice,
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap
            },
            PrimaryButtonText = "Accept and download",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        var result = await App.GetService<IDialogService>().ShowAsync(dialog);
        return result == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmRemoveAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "Remove the local IMDb index?",
            Content = "This deletes the downloaded index and disables offline IMDb matching.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        var result = await App.GetService<IDialogService>().ShowAsync(dialog);
        return result == ContentDialogResult.Primary;
    }
}
