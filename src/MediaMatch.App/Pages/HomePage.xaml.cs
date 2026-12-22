using MediaMatch.App.ViewModels;
#if !MEDIAMATH_TESTS
using System.Collections.Specialized;
using System.ComponentModel;
using MediaMatch.Application.Metadata;
using MediaMatch.App.Dialogs;
using MediaMatch.App.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
#endif

namespace MediaMatch.App.Pages;

#if !MEDIAMATH_TESTS
public sealed partial class HomePage : Page
{
    public HomeViewModel ViewModel { get; }

    private readonly RenamePanelHandoff _renameHandoff;
    private readonly NotifyCollectionChangedEventHandler _presetsChangedHandler;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly PropertyChangedEventHandler _shellStatusPropertyChangedHandler;
    private readonly HomeStatusAnnouncementPolicy _statusAnnouncementPolicy = new();
    private readonly PageFocusReturn _focusReturn;
    private PageFocusReturn.Request? _pendingUndoFocus;

    public HomePage()
    {
        _focusReturn = new(this);
        ViewModel = App.GetService<HomeViewModel>();
        InitializeComponent();
        _renameHandoff = new(ViewModel, () => ModeSelectorBar.SelectedItem = RenameMode);

        // Wire mode panels to their DI-resolved ViewModels (the parameterless
        // constructors only exist for design-time / XAML binding initialization).
        SfvPanel.SetViewModel(App.GetService<SfvPanelViewModel>());
        EpisodesPanel.SetViewModel(App.GetService<EpisodesPanelViewModel>());
        EpisodesPanel.SetLoadedFilesProvider(() =>
            ViewModel.OriginalFiles.Select(file => file.FilePath).ToArray());
        EpisodesPanel.RenameHandoffRequested += EpisodesPanel_RenameHandoffRequested;
        SubtitlesPanel.SetViewModel(App.GetService<SubtitlePanelViewModel>());
        SubtitlesPanel.ViewModel.SetLoadedFilesProvider(() =>
            ViewModel.OriginalFiles.Select(file => file.FilePath).ToArray());
        FilterPanel.SetViewModel(App.GetService<FilterPanelViewModel>());
        ListPanel.SetViewModel(App.GetService<ListPanelViewModel>());
        ListPanel.RenameHandoffRequested += _renameHandoff.SendList;
        FilterPanel.UseLoadedRenameFilesRequested += FilterPanel_UseLoadedRenameFilesRequested;
        FilterPanel.SendFilteredFilesRequested += FilterPanel_SendFilteredFilesRequested;
        FilterPanel.InspectMediaInfoRequested += Panel_InspectMediaInfoRequested;
        SfvPanel.InspectMediaInfoRequested += Panel_InspectMediaInfoRequested;
        ListPanel.InspectMediaInfoRequested += Panel_InspectMediaInfoRequested;
        HomeContentGrid.ContextRequested += HomeContentGrid_ContextRequested;
        UpdateDatasourceMenuAvailability();

        // Wire the notification InfoBar to the NotificationService
        var notificationService = App.GetService<NotificationService>();
        notificationService.SetInfoBar(NotificationBar);
        ViewModel.SetNotificationService(notificationService);

        // Rebuild the presets flyout whenever the collection changes.
        // Store the handler so we can unsubscribe on Unloaded — HomeViewModel is a
        // singleton, so a leaked subscription would keep this page alive forever.
        _presetsChangedHandler = (_, _) => RebuildPresetsFlyout();
        _viewModelPropertyChangedHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(HomeViewModel.ActiveMatchMode))
                UpdateMatchModeVisualState();
            if (e.PropertyName == nameof(HomeViewModel.WorkflowSeverity))
                UpdateWorkflowSeverity();
            if (e.PropertyName == nameof(HomeViewModel.SelectedPreset))
                RebuildPresetsFlyout();
            if (e.PropertyName == nameof(HomeViewModel.CanEditInput))
                UpdatePresetAvailability();
            if (e.PropertyName == nameof(HomeViewModel.CompletedBatchSummary) &&
                IsLoaded)
            {
                LiveRegionAnnouncer.Raise(
                    CompletedBatchActionStrip,
                    ViewModel.CompletedBatchSummary);
            }
            UpdateActiveToolStatus();
        };
        _shellStatusPropertyChangedHandler = (_, _) => UpdateActiveToolStatus();
        Loaded += HomePage_Loaded;
        Unloaded += HomePage_Unloaded;
    }

    private void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        EpisodesPanel.ViewModel.AttachToLiveConfiguration();
        ViewModel.Presets.CollectionChanged -= _presetsChangedHandler;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        ViewModel.UndoLastCommand.PropertyChanged -= UndoLastCommand_PropertyChanged;
        ViewModel.Presets.CollectionChanged += _presetsChangedHandler;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        ViewModel.UndoLastCommand.PropertyChanged += UndoLastCommand_PropertyChanged;
        SubscribeToPanelStatus();
        UpdateMatchModeVisualState();
        UpdateWorkflowSeverity();
        UpdateActiveToolContext();
        RebuildPresetsFlyout();
        HomeContentGrid.LayoutUpdated -= HomeContentGrid_LayoutUpdated;
        HomeContentGrid.LayoutUpdated += HomeContentGrid_LayoutUpdated;
    }

    private void HomePage_Unloaded(object sender, RoutedEventArgs e)
    {
        _focusReturn.Cancel();
        _pendingUndoFocus = null;
        ViewModel.UndoLastCommand.PropertyChanged -= UndoLastCommand_PropertyChanged;
        ViewModel.Presets.CollectionChanged -= _presetsChangedHandler;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        UnsubscribeFromPanelStatus();
        HomeContentGrid.LayoutUpdated -= HomeContentGrid_LayoutUpdated;
        EpisodesPanel.ViewModel.DetachFromLiveConfiguration();
    }

    private void HomeContentGrid_LayoutUpdated(object? sender, object e) => UpdateHomeContentHeight();

    private void UpdateDatasourceMenuAvailability()
    {
        var television = new[]
        {
            (DatasourceTvMazeMenuItemControl, ViewModel.TvMazeDatasource),
            (DatasourceTmdbTvMenuItemControl, ViewModel.TmdbTvDatasource),
            (DatasourceTvDbMenuItemControl, ViewModel.TvDbDatasource),
            (DatasourceOmdbTvMenuItemControl, ViewModel.OmdbTvDatasource)
        };
        var movies = new[]
        {
            (DatasourceImdbLocalMenuItemControl, ViewModel.ImdbLocalDatasource),
            (DatasourceWikidataMenuItemControl, ViewModel.WikidataDatasource),
            (DatasourceTmdbMovieMenuItemControl, ViewModel.TmdbMovieDatasource),
            (DatasourceOmdbMovieMenuItemControl, ViewModel.OmdbMovieDatasource)
        };
        var anime = new[]
        {
            (DatasourceAniListMenuItemControl, ViewModel.AniListDatasource),
            (DatasourceJikanMenuItemControl, ViewModel.JikanDatasource)
        };

        UpdateCategoryAvailability(DatasourceTvEpisodesCategoryItem, television);
        UpdateCategoryAvailability(DatasourceMoviesCategoryItem, movies);
        UpdateCategoryAvailability(DatasourceAnimeCategoryItem, anime);
    }

    private static void UpdateCategoryAvailability(
        MenuFlyoutSubItem category,
        IEnumerable<(RadioMenuFlyoutItem Item, DatasourceMenuItem Model)> items)
    {
        var hasAvailableItem = false;
        foreach (var (item, model) in items)
        {
            item.Visibility = model.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
            hasAvailableItem |= model.IsAvailable;
        }
        category.Visibility = hasAvailableItem ? Visibility.Visible : Visibility.Collapsed;
    }

    // The page content sits in a vertical ScrollViewer so the review lists keep their minimum height when
    // the console shrinks the page (520x640 DIP). An explicit Height keeps the star row finite so the lists
    // still virtualize and scroll internally instead of measuring every item.
    private void UpdateHomeContentHeight()
    {
        var emptyStateActionsVisibility = HomePageLayoutMetrics.ShowEmptyStateControls(
            HomePageScrollViewer.ViewportWidth,
            HomePageScrollViewer.ViewportHeight)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (EmptyStateActions.Visibility != emptyStateActionsVisibility)
            EmptyStateActions.Visibility = emptyStateActionsVisibility;

        var rows = HomeContentGrid.RowDefinitions;
        var rowHeights = new double[rows.Count];
        for (var i = 0; i < rows.Count; i++)
            rowHeights[i] = rows[i].ActualHeight;

        var listViewportMinimum = HomePageLayoutMetrics.ListViewportMinimum(MeasureFirstReviewRowHeight());
        var pairedPaneMinimum = Math.Max(
            RenamePanel.MinHeight,
            HomePageLayoutMetrics.PaneMinimumHeight(
                PairedReviewHeader.ActualHeight,
                RenamePanel.RowSpacing,
                PairedReviewBorder.BorderThickness.Top + PairedReviewBorder.BorderThickness.Bottom,
                listViewportMinimum));
        FrameworkElement? activeFlexibleRow = null;
        var minimumListArea = 0.0;
        if (RenamePanel.Visibility == Visibility.Visible)
        {
            activeFlexibleRow = RenamePanel;
            minimumListArea = pairedPaneMinimum;
        }
        if (EpisodesPanel.Visibility == Visibility.Visible)
        {
            activeFlexibleRow = EpisodesPanel;
            minimumListArea = EpisodesPanel.MinHeight;
        }
        else if (SubtitlesPanel.Visibility == Visibility.Visible)
        {
            activeFlexibleRow = SubtitlesPanel;
            minimumListArea = SubtitlesPanel.MinHeight;
        }
        else if (FilterPanel.Visibility == Visibility.Visible)
        {
            activeFlexibleRow = FilterPanel;
            minimumListArea = FilterPanel.MinHeight;
        }
        else if (SfvPanel.Visibility == Visibility.Visible)
        {
            activeFlexibleRow = SfvPanel;
        }
        else if (ListPanel.Visibility == Visibility.Visible)
        {
            activeFlexibleRow = ListPanel;
        }

        var target = HomePageLayoutMetrics.ContentHeight(
            HomePageScrollViewer.ViewportHeight,
            HomeContentGrid.Padding.Top + HomeContentGrid.Padding.Bottom,
            HomeContentGrid.RowSpacing,
            rowHeights,
            Grid.GetRow(RenamePanel),
            minimumListArea,
            activeFlexibleRow?.Margin.Top ?? 0,
            activeFlexibleRow?.Margin.Bottom ?? 0);

        if (double.IsNaN(target))
            return;
        if (double.IsNaN(HomeContentGrid.Height) || Math.Abs(HomeContentGrid.Height - target) > 0.5)
            HomeContentGrid.Height = target;
    }

    // The first realized paired row sizes the list minimum so one full row remains visible.
    private double MeasureFirstReviewRowHeight() =>
        PairedReviewList.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 } row
            ? row.ActualHeight
            : 0;

    private void UpdateMatchModeVisualState()
    {
        var stateName = ViewModel.ActiveMatchMode switch
        {
            "episode" => "EpisodeMatchMode",
            "movie" => "MovieMatchMode",
            "music" => "MusicMatchMode",
            "smart" => "SmartMatchMode",
            _ => "InactiveMatchMode"
        };
        if (!VisualStateManager.GoToState(this, stateName, useTransitions: true))
            App.GetService<ILogger<HomePage>>().LogWarning("Unable to activate match mode visual state {StateName}", stateName);
    }

    private void UpdateWorkflowSeverity()
    {
        WorkflowGuidanceBar.Severity = ViewModel.WorkflowSeverity switch
        {
            HomeWorkflowSeverity.Success => InfoBarSeverity.Success,
            HomeWorkflowSeverity.Warning => InfoBarSeverity.Warning,
            HomeWorkflowSeverity.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
    }

    private void RebuildPresetsFlyout()
    {
        PresetsFlyout.Items.Clear();

        foreach (var preset in ViewModel.Presets)
        {
            var isActive = ViewModel.SelectedPreset?.Name == preset.Name;
            var item = new MenuFlyoutItem
            {
                Text = preset.Name,
                Tag = preset,
                Icon = new FontIcon { Glyph = isActive ? "\uE73E" : "\uE762" }
            };
            AutomationProperties.SetName(item, item.Text);
            var hint = PresetMenuHint(preset, ViewModel.GetDatasourceDisplayName);
            AutomationProperties.SetHelpText(item, hint);
            ToolTipService.SetToolTip(item, hint);
            if (!string.IsNullOrWhiteSpace(preset.KeyboardShortcut))
                item.KeyboardAcceleratorTextOverride = preset.KeyboardShortcut;
            if (isActive)
                item.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            item.Click += (s, _) =>
            {
                if (s is MenuFlyoutItem { Tag: Core.Configuration.PresetDefinitionSettings p })
                    ViewModel.TrySelectPreset(p);
            };
            PresetsFlyout.Items.Add(item);
        }

        if (ViewModel.Presets.Count > 0)
        {
            PresetsFlyout.Items.Add(new MenuFlyoutSeparator());

            if (ViewModel.HasActivePreset)
            {
                var clearItem = new MenuFlyoutItem
                {
                    Text = "Clear Preset",
                    Icon = new FontIcon { Glyph = "\uE711" }
                };
                AutomationProperties.SetName(clearItem, clearItem.Text);
                clearItem.Click += (_, _) => ViewModel.TrySelectPreset(null);
                PresetsFlyout.Items.Add(clearItem);
            }
        }

        var editItem = new MenuFlyoutItem
        {
            Text = "Edit Presets\u2026",
            Icon = new FontIcon { Glyph = "\uE70F" },
            Command = ViewModel.EditPresetsCommand
        };
        AutomationProperties.SetName(editItem, editItem.Text);
        PresetsFlyout.Items.Add(editItem);
        UpdatePresetAvailability();
    }

    private void UpdatePresetAvailability()
    {
        foreach (var item in PresetsFlyout.Items.OfType<MenuFlyoutItem>())
            item.IsEnabled = ViewModel.CanEditInput;
    }

    private static string PresetMenuHint(
        Core.Configuration.PresetDefinitionSettings preset,
        Func<string, string> getDatasourceDisplayName)
    {
        var inputFolder = string.IsNullOrWhiteSpace(preset.InputFolder)
            ? "current folder"
            : preset.InputFolder;
        var provider = getDatasourceDisplayName(preset.Datasource);
        var shortcut = string.IsNullOrWhiteSpace(preset.KeyboardShortcut)
            ? "none"
            : preset.KeyboardShortcut;
        return $"Folder: {inputFolder} · Provider: {provider} · Shortcut: {shortcut}";
    }

    private void Page_DragOver(object sender, DragEventArgs e) =>
        SetDropFeedback(e, "Add files and folders");

    private void SourceFiles_DragOver(object sender, DragEventArgs e) =>
        SetDropFeedback(e, "Drop to add files and folders");

    private void SetDropFeedback(DragEventArgs e, string caption)
    {
        e.Handled = true;
        if (!IsLoaded || !IsRenameModeActive || !ViewModel.CanAcceptDrop ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.DragUIOverride.IsCaptionVisible = false;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = caption;
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void Page_Drop(object sender, DragEventArgs e) =>
        await AddDroppedItemsAsync(e, requireRenameMode: true);

    private async void SourceFiles_Drop(object sender, DragEventArgs e) =>
        await AddDroppedItemsAsync(e, requireRenameMode: false);

    private async Task AddDroppedItemsAsync(DragEventArgs e, bool requireRenameMode)
    {
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.None;
        if ((requireRenameMode && !IsRenameModeActive) ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        var deferral = e.GetDeferral();
        try
        {
            var added = await _renameHandoff.TryDropAsync(
                () => IsLoaded && IsRenameModeActive,
                async () =>
                {
                    var items = await e.DataView.GetStorageItemsAsync();
                    return items.Select(item => item.Path)
                        .Where(path => !string.IsNullOrWhiteSpace(path))
                        .ToArray();
                });
            if (added)
                e.AcceptedOperation = DataPackageOperation.Copy;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void ModeSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        NotificationBar.IsOpen = false;
        // Show/hide panels based on selected mode
        RenamePanel.Visibility = sender.SelectedItem == RenameMode ? Visibility.Visible : Visibility.Collapsed;
        EpisodesPanel.Visibility = sender.SelectedItem == EpisodesMode ? Visibility.Visible : Visibility.Collapsed;
        SubtitlesPanel.Visibility = sender.SelectedItem == SubtitlesMode ? Visibility.Visible : Visibility.Collapsed;
        SfvPanel.Visibility = sender.SelectedItem == SfvMode ? Visibility.Visible : Visibility.Collapsed;
        FilterPanel.Visibility = sender.SelectedItem == FilterMode ? Visibility.Visible : Visibility.Collapsed;
        ListPanel.Visibility = sender.SelectedItem == ListMode ? Visibility.Visible : Visibility.Collapsed;
        UpdateActiveToolContext();
        if (sender.SelectedItem == EpisodesMode)
            EpisodesPanel.NotifyLoadedFilesChanged();
        if (sender.SelectedItem == SubtitlesMode)
            SubtitlesPanel.ViewModel.NotifyLoadedFilesChanged();
    }

    private async void EpisodesPanel_RenameHandoffRequested(
        object? sender,
        EpisodesRenameHandoffEventArgs e) =>
        await _renameHandoff.SendEpisodesAsync(EpisodesPanel.ViewModel, e);

    private void FilterPanel_UseLoadedRenameFilesRequested(object? sender, EventArgs e)
    {
        FilterPanel.ViewModel.UseLoadedRenameFiles(
            ViewModel.OriginalFiles.Select(file => file.FilePath));
    }

    private void FilterPanel_SendFilteredFilesRequested(object? sender, EventArgs e) =>
        _renameHandoff.SendFiltered(FilterPanel.ViewModel);

    private void PairedReviewList_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Space)
            return;

        var focused = args.OriginalSource as DependencyObject
            ?? FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        if (focused is null)
            return;
        for (var element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is CheckBox or TextBox or PasswordBox or RichEditBox or AutoSuggestBox)
                return;

            if (element is ListViewItem { Content: PairedReviewItemViewModel pair })
            {
                if (IsWithinReviewRegion(focused))
                {
                    if (!pair.CanSelectReview)
                        return;
                    pair.IsReviewSelected = !pair.IsReviewSelected;
                }
                else
                {
                    if (!pair.CanSelectSource)
                        return;
                    pair.IsSourceSelected = !pair.IsSourceSelected;
                }
                args.Handled = true;
                return;
            }
        }
    }

    private async void MatchByProviderId_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: PairedReviewItemViewModel pair } button ||
            pair.Review is not { } row ||
            !ViewModel.MatchByProviderIdCommand.CanExecute(row))
        {
            return;
        }

        var request = _focusReturn.Capture(button);
        await ViewModel.MatchByProviderIdCommand.ExecuteAsync(row);
        RestoreReviewFocus(request, pair);
    }

    private async void ChooseMatch_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: PairedReviewItemViewModel pair } button ||
            pair.Review is not { } row ||
            !ViewModel.ChooseMatchCommand.CanExecute(row))
        {
            return;
        }

        var request = _focusReturn.Capture(button);
        await ViewModel.ChooseMatchCommand.ExecuteAsync(row);
        RestoreReviewFocus(request, pair);
    }

    private async void MatchPreviewButton_Click(
        object sender,
        RoutedEventArgs args) =>
        await RunMatchWithFocusReturnAsync();

    private async Task RunMatchWithFocusReturnAsync(bool isShortcut = false)
    {
        if (!ViewModel.MatchCommand.CanExecute(null))
            return;

        var request = _focusReturn.Capture(MatchPreviewButton, isShortcut);
        var shortcut = !isShortcut ? null : request.Target switch
        {
            ListViewItem { Content: PairedReviewItemViewModel row } => new ReviewShortcutOrigin(row, null),
            { DataContext: PairedReviewItemViewModel row } target => new ReviewShortcutOrigin(row, ReviewControlId(target)),
            _ => null
        };
        if (shortcut is { IsReviewOnly: true })
        {
            request.TryFollowRemoval = item =>
                item.Content is PairedReviewItemViewModel next &&
                PairedReviewList.IndexFromContainer(item) >= 0 &&
                shortcut.TryFollowRemoval(ViewModel.PairedReviewRows, next);
        }

        var match = ViewModel.MatchCommand.ExecuteAsync(null);
        // Match clears the old preview synchronously. Account for a container
        // taking focus during layout before yielding to any subsequent UIA move.
        if (request.TryFollowRemoval is not null && XamlRoot is { } root &&
            ReferenceEquals(request.Root, root.Content))
        {
            PairedReviewList.UpdateLayout();
            request.RecordRemovalFallback(FocusManager.GetFocusedElement(root) as DependencyObject);
        }
        await match;
        PairedReviewItemViewModel? affectedRow = null;
        if (!isShortcut && ViewModel.LastCancelledMatchPath is { } path)
            affectedRow = ViewModel.PairedReviewRows.FirstOrDefault(
                pair => string.Equals(pair.Key, path, StringComparison.OrdinalIgnoreCase));
        RestoreReviewFocus(request, affectedRow, shortcut);
    }

    private static string ReviewControlId(Control control) =>
        FocusReturnPolicy.ResolveFocusIdentity(AutomationProperties.GetAutomationId(control), control.Name);

    // Click captures the invoker before the bound command disables the button.
    // Keep the binding as the sole executor; Ctrl+Z observes the same completion.
    private void UndoBatchButton_Click(object sender, RoutedEventArgs args) =>
        _pendingUndoFocus = _focusReturn.Capture(UndoBatchButton);

    private void UndoLastCommand_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ViewModel.UndoLastCommand.IsRunning) ||
            ViewModel.UndoLastCommand.IsRunning || _pendingUndoFocus is not { } request)
        {
            return;
        }

        _pendingUndoFocus = null;
        RestoreReviewFocus(request);
    }

    private void RestoreReviewFocus(
        PageFocusReturn.Request request,
        PairedReviewItemViewModel? affectedRow = null,
        ReviewShortcutOrigin? shortcut = null) =>
        _focusReturn.Queue(request, () =>
        {
            if (!IsRenameModeActive)
                return [];

            Control? invoker;
            if (shortcut is not null)
            {
                // Preview additions run on the dispatcher before this low-priority return.
                affectedRow = shortcut.ResolveRow(ViewModel.PairedReviewRows);
                invoker = affectedRow is null ? null : FindActionableReviewControl(affectedRow, shortcut);
            }
            else
            {
                invoker = affectedRow is null || ReferenceEquals(request.Target?.DataContext, affectedRow)
                    ? request.Target
                    : null;
            }

            return FocusReturnPolicy.OrderReviewTargets(
                _focusReturn.Candidate(invoker),
                _focusReturn.Candidate(affectedRow is null ? null : FindActionableReviewControl(affectedRow)),
                _focusReturn.Candidate(MatchPreviewButton),
                _focusReturn.Candidate(FindActionableReviewControl()),
                _focusReturn.Candidate(PairedReviewList));
        });

    private Control? FindActionableReviewControl(
        PairedReviewItemViewModel? affectedRow = null,
        ReviewShortcutOrigin? shortcut = null)
    {
        for (var index = 0; index < PairedReviewList.Items.Count; index++)
        {
            if (affectedRow is not null &&
                !ReferenceEquals(PairedReviewList.Items[index], affectedRow))
            {
                continue;
            }

            if (affectedRow is not null && PairedReviewList.ContainerFromIndex(index) is null)
            {
                PairedReviewList.ScrollIntoView(affectedRow);
                PairedReviewList.UpdateLayout();
            }

            if (PairedReviewList.ContainerFromIndex(index) is not ListViewItem container ||
                (affectedRow is not null && !ReferenceEquals(container.Content, affectedRow)))
                continue;

            if (shortcut?.IsContainer == true)
                return container;

            var target = FindDescendant<Control>(
                container,
                child =>
                    (affectedRow is null || ReferenceEquals(child.DataContext, affectedRow)) &&
                    (shortcut is not null
                        ? shortcut.MatchesControl(ReviewControlId(child))
                        : AutomationProperties.GetAutomationId(child) is "ChooseMatchButton" or "MatchByProviderIdButton") &&
                    _focusReturn.CanReceiveFocus(child));
            if (target is not null)
                return target;
        }

        return null;
    }

    private async void EditDestinationFileName_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PairedReviewItemViewModel pair } &&
            pair.Review is { } row &&
            ViewModel.EditDestinationFileNameCommand.CanExecute(row))
        {
            await ViewModel.EditDestinationFileNameCommand.ExecuteAsync(row);
            PairedReviewList.Focus(FocusState.Programmatic);
        }
    }

    private async void ChooseDestinationFolder_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PairedReviewItemViewModel pair } &&
            pair.Review is { } row &&
            ViewModel.ChooseDestinationFolderCommand.CanExecute(row))
        {
            await ViewModel.ChooseDestinationFolderCommand.ExecuteAsync(row);
            PairedReviewList.Focus(FocusState.Programmatic);
        }
    }

    private void SkipReviewedUnit_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PairedReviewItemViewModel pair } &&
            pair.Review is { } row &&
            ViewModel.SkipReviewedUnitCommand.CanExecute(row))
        {
            ViewModel.SkipReviewedUnitCommand.Execute(row);
            PairedReviewList.Focus(FocusState.Programmatic);
        }
    }

    private async void PageKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        var isTextEntryFocused = IsTextEntryFocused();
        if (isTextEntryFocused)
            return;

        var isConsoleOpen = App.MainWindow.IsCommandConsoleOpen;
        var hasOpenDialog = App.MainWindow.HasOpenModalDialog();
        if (!KeyboardShortcutPolicy.CanUseHomeSurface(
                isTextEntryFocused,
                isConsoleOpen,
                hasOpenDialog))
        {
            return;
        }

        if (sender.Modifiers == VirtualKeyModifiers.Control &&
            (int)sender.Key >= (int)VirtualKey.Number1 &&
            (int)sender.Key <= (int)VirtualKey.Number6)
        {
            SelectModeByShortcut((int)sender.Key - (int)VirtualKey.Number1);
            args.Handled = true;
            return;
        }

        var canRunRenameCommand = (bool commandEnabled) =>
            KeyboardShortcutPolicy.CanRunRenameCommand(
                IsRenameModeActive,
                commandEnabled,
                isTextEntryFocused,
                isConsoleOpen,
                hasOpenDialog);
        switch (sender.Key)
        {
            case VirtualKey.A when sender.Modifiers == VirtualKeyModifiers.Control:
                if (!IsRenameModeActive)
                    return;
                if (IsWithinReviewRegion())
                {
                    if (ViewModel.SelectAllReviewedCommand.CanExecute(null))
                        ViewModel.SelectAllReviewedCommand.Execute(null);
                }
                else if (ViewModel.SelectAllCommand.CanExecute(null))
                {
                    ViewModel.SelectAllCommand.Execute(null);
                }
                args.Handled = true;
                break;

            case VirtualKey.Delete when sender.Modifiers == VirtualKeyModifiers.None:
                if (IsRenameModeActive && ViewModel.RemoveSelectedCommand.CanExecute(null))
                    ViewModel.RemoveSelectedCommand.Execute(null);
                args.Handled = true;
                break;

            case VirtualKey.Z when sender.Modifiers == VirtualKeyModifiers.Control:
                if (IsRenameModeActive && ViewModel.UndoLastCommand.CanExecute(null))
                {
                    _pendingUndoFocus = _focusReturn.Capture(UndoBatchButton, isShortcut: true);
                    ViewModel.UndoLastCommand.Execute(null);
                }
                else if (IsRenameModeActive && !ViewModel.ShellIsBusy)
                    ViewModel.StatusMessage = "Nothing to undo.";
                args.Handled = true;
                break;

            case VirtualKey.F5 when sender.Modifiers == VirtualKeyModifiers.None:
                if (IsRenameModeActive && ViewModel.RefreshCommand.CanExecute(null))
                    ViewModel.RefreshCommand.Execute(null);
                args.Handled = true;
                break;

            case VirtualKey.O when sender.Modifiers == VirtualKeyModifiers.Control:
                args.Handled = true;
                if (canRunRenameCommand(ViewModel.AddFilesCommand.CanExecute(null)))
                    await ViewModel.AddFilesCommand.ExecuteAsync(null);
                break;

            case VirtualKey.M when sender.Modifiers == VirtualKeyModifiers.Control:
                args.Handled = true;
                if (canRunRenameCommand(ViewModel.MatchCommand.CanExecute(null)))
                    await RunMatchWithFocusReturnAsync(isShortcut: true);
                break;

            case VirtualKey.T when
                sender.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift):
                args.Handled = true;
                if (canRunRenameCommand(ViewModel.TestPlanCommand.CanExecute(null)))
                    await ViewModel.TestPlanCommand.ExecuteAsync(null);
                break;

            case VirtualKey.P when sender.Modifiers == VirtualKeyModifiers.Control:
                args.Handled = true;
                if (canRunRenameCommand(ViewModel.CanEditInput))
                    PresetsDropDown.Flyout.ShowAt(PresetsDropDown);
                break;
        }
    }

    internal async Task ApplyReviewedShortcutAsync()
    {
        if (KeyboardShortcutPolicy.CanRunRenameCommand(
                IsRenameModeActive, ViewModel.RenameCommand.CanExecute(null), IsTextEntryFocused(),
                App.MainWindow.IsCommandConsoleOpen, App.MainWindow.HasOpenModalDialog()))
            await ViewModel.RenameCommand.ExecuteAsync(null);
    }

    private void SelectModeByShortcut(int modeIndex)
    {
        SelectorBarItem?[] modes =
        [
            RenameMode,
            EpisodesMode,
            SubtitlesMode,
            SfvMode,
            FilterMode,
            ListMode
        ];
        if ((uint)modeIndex < (uint)modes.Length)
            ModeSelectorBar.SelectedItem = modes[modeIndex];
    }

    private bool IsRenameModeActive =>
        ModeSelectorBar.SelectedItem is null ||
        ReferenceEquals(ModeSelectorBar.SelectedItem, RenameMode);

    private IEnumerable<IHomePanelStatusProvider> PanelStatusProviders()
    {
        yield return EpisodesPanel.ViewModel;
        yield return SubtitlesPanel.ViewModel;
        yield return SfvPanel.ViewModel;
        yield return FilterPanel.ViewModel;
        yield return ListPanel.ViewModel;
    }

    private void SubscribeToPanelStatus()
    {
        UnsubscribeFromPanelStatus();
        foreach (var provider in PanelStatusProviders())
            provider.PropertyChanged += _shellStatusPropertyChangedHandler;
    }

    private void UnsubscribeFromPanelStatus()
    {
        foreach (var provider in PanelStatusProviders())
            provider.PropertyChanged -= _shellStatusPropertyChangedHandler;
    }

    private IHomePanelStatusProvider ActivePanelStatusProvider()
    {
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, EpisodesMode))
            return EpisodesPanel.ViewModel;
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, SubtitlesMode))
            return SubtitlesPanel.ViewModel;
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, SfvMode))
            return SfvPanel.ViewModel;
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, FilterMode))
            return FilterPanel.ViewModel;
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, ListMode))
            return ListPanel.ViewModel;
        return ViewModel;
    }

    private string ActivePanelLabel()
    {
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, EpisodesMode))
            return "Episodes";
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, SubtitlesMode))
            return "Subtitles";
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, SfvMode))
            return "SFV";
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, FilterMode))
            return "Filter";
        if (ReferenceEquals(ModeSelectorBar.SelectedItem, ListMode))
            return "List";
        return "Rename";
    }

    private void UpdateActiveToolContext()
    {
        var renameVisibility = IsRenameModeActive ? Visibility.Visible : Visibility.Collapsed;
        PresetsPanel.Visibility = renameVisibility;
        FileMatchingCommandBar.Visibility = renameVisibility;
        RenameBatchProgressArea.Visibility = renameVisibility;
        WorkflowGuidanceArea.Visibility = renameVisibility;
        RenameModeSummary.Visibility = renameVisibility;
        UpdateActiveToolStatus();
        UpdateHomeContentHeight();
    }

    private void UpdateActiveToolStatus()
    {
        if (!IsLoaded)
            return;

        var provider = ActivePanelStatusProvider();
        var panelName = ActivePanelLabel();
        StatusMessageText.Text = provider.ShellStatusMessage;
        StatusMetricsText.Text = provider.ShellStatusMetrics;
        StatusBusyRing.IsActive = provider.ShellIsBusy;
        ToolTipService.SetToolTip(StatusMessageText, provider.ShellStatusMessage);
        ToolTipService.SetToolTip(StatusMetricsText, provider.ShellStatusMetrics);
        AutomationProperties.SetName(StatusBarGrid, $"{panelName} status");
        AutomationProperties.SetName(StatusMessageText, $"{panelName}: {provider.ShellStatusMessage}");
        AutomationProperties.SetName(StatusMetricsText, $"{panelName} metrics: {provider.ShellStatusMetrics}");
        if (_statusAnnouncementPolicy.TryGetAnnouncement(
                provider,
                provider.ShellIsBusy,
                provider.ShellIsLoading,
                provider.ShellStatusMessage,
                out var announcement))
        {
            LiveRegionAnnouncer.Raise(
                StatusMessageText,
                announcement);
        }
    }

    private bool IsTextEntryFocused()
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused)
            return false;

        for (var element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox)
                return true;
        }

        return false;
    }

    private bool IsWithinReviewRegion() =>
        FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused &&
        IsWithinReviewRegion(focused);

    private static bool IsWithinReviewRegion(DependencyObject focused)
    {
        for (var element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement { Tag: string tag } &&
                string.Equals(tag, "review", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static T? FindDescendant<T>(
        DependencyObject root,
        Func<T, bool> predicate)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match && predicate(match))
                return match;
            var descendant = FindDescendant(child, predicate);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }

    private void SelectAllSourceFiles_Click(object sender, RoutedEventArgs e)
    {
        var selectAll = ViewModel.AreAllOriginalFilesSelected != true;
        ViewModel.SetOriginalFilesSelected(selectAll);
        if (sender is CheckBox checkBox)
            checkBox.IsChecked = ViewModel.AreAllOriginalFilesSelected;
    }

    private void SelectAllReviewedFiles_Click(object sender, RoutedEventArgs e)
    {
        var selectAll = ViewModel.AreAllReviewedFilesSelected != true;
        ViewModel.SetReviewedFilesSelected(selectAll);
        if (sender is CheckBox checkBox)
            checkBox.IsChecked = ViewModel.AreAllReviewedFilesSelected;
    }

    private async void MediaInfoInspector_Click(object sender, RoutedEventArgs e)
    {
        var selected = ViewModel.OriginalFiles.Where(file => file.IsSelected).ToList();
        await ShowMediaInfoInspectorAsync(selected.Count == 1 ? selected[0].FilePath : null);
    }

    private void HomeContentGrid_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        // Keyboard requests originate on the container, above the template's file flyout.
        if (args.TryGetPosition(sender, out _))
            return;

        for (var element = args.OriginalSource as DependencyObject; element is not null;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox)
                return;
            if (element is not ListViewItem row)
                continue;

            if (row.ContentTemplateRoot is FrameworkElement { ContextFlyout: MenuFlyout menu } target &&
                menu.Items.FirstOrDefault() is MenuFlyoutItem { Tag: string { Length: > 0 } })
            {
                args.Handled = true;
                menu.ShowAt(target);
            }
            return;
        }
    }

    private async void InspectMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string { Length: > 0 } filePath })
            await ShowMediaInfoInspectorAsync(filePath);
    }

    private async void Panel_InspectMediaInfoRequested(string filePath) =>
        await ShowMediaInfoInspectorAsync(filePath);

    private async Task ShowMediaInfoInspectorAsync(string? filePath)
    {
        try
        {
            var vm = App.GetService<MediaInfoInspectorViewModel>();
            await App.GetService<IDialogService>()
                .ShowAsync(new MediaInfoInspectorDialog(vm, filePath));
        }
        catch (Exception ex)
        {
            App.GetService<ILogger<HomePage>>()
                .LogWarning(ex, "Unable to show the MediaInfo inspector");
        }
    }
}
#endif

/// <summary>The page's handoff decisions, independent of the WinUI selector control.</summary>
internal sealed class RenamePanelHandoff(HomeViewModel viewModel, Action showRename)
{
    private const string Busy = "Rename is busy. Wait for it to finish, then try again.";
    private const string Unavailable = "One or more requested files are unavailable. Check the files and try again.";
    private HomeViewModel ViewModel { get; } = viewModel;

    internal async Task<bool> TryDropAsync(Func<bool> isRenameActive, Func<Task<string[]>> readPaths)
    {
        var version = ViewModel.InputVersion;
        if (!CanDrop()) return false;
        string[] paths;
        try
        {
            paths = await readPaths();
        }
        catch (Exception ex)
        {
            ViewModel.ReportDroppedItemsError(ex);
            return false;
        }

        return CanDrop() && await ViewModel.AddDroppedPathsAsync(paths);

        bool CanDrop()
        {
            if (isRenameActive() && ViewModel.CanAcceptDrop && version == ViewModel.InputVersion)
                return true;
            ViewModel.ReportDropRefused();
            return false;
        }
    }

    internal async Task SendEpisodesAsync(EpisodesPanelViewModel panel, EpisodesRenameHandoffEventArgs handoff)
    {
        if (handoff.LoadedFiles.Count == 0)
            return;

        if (!ViewModel.CanReplaceInput)
        {
            panel.StatusMessage = Busy;
            return;
        }

        var preview = ViewModel.PreviewEpisodesHandoffAsync(handoff);
        if (panel.StatusMessage == Busy)
            panel.StatusMessage = string.Empty;
        showRename();
        await preview;
    }

    internal void SendFiltered(FilterPanelViewModel panel)
    {
        var paths = panel.GetFilteredFilePaths();
        if (paths.Count == 0)
        {
            panel.StatusMessage = "No files match the current filters.";
            return;
        }

        if (SendFilesToRename(paths, "filtered") is { } refusal)
            panel.StatusMessage = refusal;
        else if (panel.StatusMessage is Busy or Unavailable)
            panel.StatusMessage = string.Empty;
    }

    internal void SendList(object? sender, ListRenameHandoffEventArgs e) =>
        e.Refusal = SendFilesToRename(e.FilePaths, "list");

    private string? SendFilesToRename(
        IReadOnlyCollection<string> paths,
        string source)
    {
        if (!ViewModel.CanReplaceInput) return Busy;
        if (paths.Count == 0 || !paths.All(File.Exists)) return Unavailable;

        var selectedPaths = paths.ToHashSet(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var accepted = ViewModel.TryReplaceInput(selectedPaths, () =>
        {
            ViewModel.AddFiles(paths);
        }, addedCount =>
        {
            ViewModel.SetOriginalFilesSelected(false);
            ViewModel.ApplyHandoffSelection(file =>
            {
                file.IsSelected = selectedPaths.Contains(file.FilePath);
            });

            return addedCount == 0
                ? $"Selected {paths.Count} {source} file{(paths.Count == 1 ? string.Empty : "s")} in Rename."
                : $"Sent {addedCount} {source} file{(addedCount == 1 ? string.Empty : "s")} to Rename.";
        });
        if (!accepted) return Unavailable;
        showRename();
        return null;
    }
}
