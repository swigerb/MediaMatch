using System.ComponentModel;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace MediaMatch.App.Controls;

public sealed partial class SubtitlePanel : UserControl
{
    public SubtitlePanelViewModel ViewModel { get; private set; }
    private readonly List<LiveRegionAnnouncementObserver> _liveRegionObservers = [];
    private FocusState _cancelFocusToReturn = FocusState.Unfocused;
    private Button? _searchInvoker;

    public SubtitlePanel()
    {
        ViewModel = new SubtitlePanelViewModel();
        InitializeComponent();
        FindSubtitlesButton.IsEnabledChanged += (_, _) => ReturnFocusFromCancel();
        UseLoadedFilesButton.IsEnabledChanged += (_, _) => ReturnFocusFromCancel();
        // Settings is another page, so a key saved there takes effect here on the way back.
        Loaded += (_, _) =>
        {
            ViewModel.RefreshProviderAvailability();
            foreach (var observer in _liveRegionObservers)
                observer.Attach();
            AttachViewModel();
        };
        Unloaded += (_, _) =>
        {
            foreach (var observer in _liveRegionObservers)
                observer.Detach();
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _cancelFocusToReturn = FocusState.Unfocused;
        };
    }

    public void SetViewModel(SubtitlePanelViewModel vm)
    {
        foreach (var observer in _liveRegionObservers)
            observer.Detach();
        _liveRegionObservers.Clear();
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel = vm;
        Bindings.Update();
        _liveRegionObservers.AddRange(
        (LiveRegionAnnouncementObserver[])
        [
            new(
                ViewModel,
                nameof(SubtitlePanelViewModel.DownloadHint),
                () => ViewModel.DownloadHint,
                text => LiveRegionAnnouncer.Raise(SubtitleDownloadHint, text))
        ]);
        if (IsLoaded)
        {
            foreach (var observer in _liveRegionObservers)
                observer.Attach();
            AttachViewModel();
        }
    }

    public static Visibility ShowDownloadHint(bool canDownload) =>
        canDownload ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowEmptyResults(bool hasResults, bool isSearching) =>
        hasResults || isSearching ? Visibility.Collapsed : Visibility.Visible;

    private void AttachViewModel()
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        if (_cancelFocusToReturn == FocusState.Unfocused)
            CancelSearchButton.Visibility = ViewModel.IsSearching ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SubtitlePanelViewModel.IsSearching))
            UpdateCancelButton();
    }

    // Esc stops a running search from anywhere in the panel. Controls that use Esc themselves,
    // such as an open language list, handle it first.
    private void SubtitlePanel_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || !ViewModel.IsSearching)
            return;

        ViewModel.CancelSearchCommand.Execute(null);
        e.Handled = true;
    }

    // Find or Use Loaded Files is disabled while its search runs, so its focus moves to Cancel, and
    // back again once the search ends, instead of falling to the next control on the page.
    private void UpdateCancelButton()
    {
        if (ViewModel.IsSearching)
        {
            _cancelFocusToReturn = FocusState.Unfocused;
            CancelSearchButton.Visibility = Visibility.Visible;
            _searchInvoker = FindSubtitlesButton.FocusState != FocusState.Unfocused
                ? FindSubtitlesButton
                : UseLoadedFilesButton.FocusState != FocusState.Unfocused
                    ? UseLoadedFilesButton
                    : null;
            if (_searchInvoker is not null)
            {
                var focusState = _searchInvoker.FocusState == FocusState.Keyboard
                    ? FocusState.Keyboard
                    : FocusState.Programmatic;
                CancelSearchButton.Focus(focusState);
                // Cancel was only just shown; try again once it has been laid out.
                if (CancelSearchButton.FocusState == FocusState.Unfocused)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ViewModel.IsSearching && CancelSearchButton.FocusState == FocusState.Unfocused)
                            CancelSearchButton.Focus(focusState);
                    });
                }
            }
            return;
        }

        _cancelFocusToReturn = CancelSearchButton.FocusState;
        if (_cancelFocusToReturn == FocusState.Unfocused)
        {
            CancelSearchButton.Visibility = Visibility.Collapsed;
            return;
        }

        // Keep the focused Cancel visible until the button that started the search is enabled again.
        if (!DispatcherQueue.TryEnqueue(ReturnFocusFromCancel))
            ReturnFocusFromCancel();
    }

    private void ReturnFocusFromCancel()
    {
        var target = _searchInvoker is { IsEnabled: true } ? _searchInvoker : FindSubtitlesButton;
        if (_cancelFocusToReturn == FocusState.Unfocused ||
            ViewModel.IsSearching ||
            !target.IsEnabled)
        {
            return;
        }

        var focusState = _cancelFocusToReturn == FocusState.Keyboard
            ? FocusState.Keyboard
            : FocusState.Programmatic;
        _cancelFocusToReturn = FocusState.Unfocused;
        target.Focus(focusState);
        CancelSearchButton.Visibility = Visibility.Collapsed;
    }

    private void SubtitlePanel_DragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        e.Handled = true;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = UiText.Get("PanelDropForSubtitles");
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void SubtitlePanel_Drop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
                return;

            try
            {
                var paths = (await e.DataView.GetStorageItemsAsync())
                    .Select(item => item.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToArray();
                await ViewModel.LoadDroppedVideosAsync(paths);
            }
            catch (Exception ex)
            {
                ViewModel.ReportDroppedItemsError(ex);
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
