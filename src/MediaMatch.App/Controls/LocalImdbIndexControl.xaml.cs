using System.ComponentModel;
using System.Globalization;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class LocalImdbIndexControl : UserControl
{
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private string? _lastProgressAnnouncementKey;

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
        FrameworkElement? liveRegion = null;
        if (e.PropertyName == nameof(LocalImdbIndexViewModel.StatusText))
            liveRegion = LocalImdbIndexStatus;
        else if (e.PropertyName == nameof(LocalImdbIndexViewModel.ProgressText))
        {
            if (!ShouldAnnounceProgress())
                return;

            liveRegion = LocalImdbIndexProgressText;
        }
        else if (e.PropertyName == nameof(LocalImdbIndexViewModel.ErrorText) &&
                 !string.IsNullOrWhiteSpace(ViewModel.ErrorText))
        {
            liveRegion = LocalImdbIndexError;
        }

        if (liveRegion is not null)
            AnnounceLiveRegionChanged(liveRegion);
    }

    private bool ShouldAnnounceProgress()
    {
        if (string.IsNullOrWhiteSpace(ViewModel.ProgressText))
        {
            _lastProgressAnnouncementKey = null;
            return false;
        }

        var key = GetProgressAnnouncementKey(ViewModel.ProgressText);
        if (key == _lastProgressAnnouncementKey)
            return false;

        _lastProgressAnnouncementKey = key;
        return true;
    }

    private static string GetProgressAnnouncementKey(string text)
    {
        var slashIndex = text.IndexOf('/', StringComparison.Ordinal);
        if (slashIndex > 0 && text.StartsWith("Downloading", StringComparison.Ordinal))
        {
            var completedEnd = slashIndex;
            while (completedEnd > 0 && char.IsWhiteSpace(text[completedEnd - 1]))
                completedEnd--;
            var completedStart = completedEnd - 1;
            while (completedStart >= 0 &&
                   (char.IsDigit(text[completedStart]) ||
                    text[completedStart] is '.' or ','))
            {
                completedStart--;
            }

            var totalEnd = slashIndex + 1;
            while (totalEnd < text.Length && char.IsWhiteSpace(text[totalEnd]))
                totalEnd++;
            var totalStart = totalEnd;
            while (totalEnd < text.Length &&
                   (char.IsDigit(text[totalEnd]) ||
                    text[totalEnd] is '.' or ','))
            {
                totalEnd++;
            }

            if (double.TryParse(
                    text.AsSpan(completedStart + 1, completedEnd - completedStart - 1),
                    NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture,
                    out var completed) &&
                double.TryParse(
                    text.AsSpan(totalStart, totalEnd - totalStart),
                    NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture,
                    out var total) &&
                total > 0)
            {
                var decade = Math.Min(10, Math.Max(0, (int)(completed / total * 10))) * 10;
                return $"Downloading:{decade}";
            }
        }

        var separatorIndex = text.IndexOfAny([' ', '.']);
        return separatorIndex >= 0 ? text[..separatorIndex] : text;
    }

    private void AnnounceLiveRegionChanged(FrameworkElement liveRegion) =>
        DispatcherQueue.TryEnqueue(() =>
            FrameworkElementAutomationPeer.FromElement(liveRegion)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));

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
