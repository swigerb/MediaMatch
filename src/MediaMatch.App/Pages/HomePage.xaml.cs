using MediaMatch.App.ViewModels;
#if !MEDIAMATH_TESTS
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Application.Metadata;
using MediaMatch.App.Dialogs;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
#endif

namespace MediaMatch.App.Pages;

#if !MEDIAMATH_TESTS
public sealed partial class HomePage : Page
{
    public HomeViewModel ViewModel { get; }
    private PairedReviewLayout ReviewLayout => ViewModel.ReviewLayout;

    private readonly RenamePanelHandoff _renameHandoff;
    private readonly NotifyCollectionChangedEventHandler _presetsChangedHandler;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly PropertyChangedEventHandler _shellStatusPropertyChangedHandler;
    private readonly EventHandler _notificationContentChangedHandler;
    private readonly NotificationService _notificationService;
    private readonly HomeStatusAnnouncementPolicy _statusAnnouncementPolicy = new();
    private bool _activeToolStatusQueued;
    private readonly HomeNotificationState _notificationState = new();
    private string _activeMode = "rename";
    private readonly List<KeyboardAccelerator> _presetAccelerators = [];
    private readonly PageFocusReturn _focusReturn;
    private PageFocusReturn.Request? _pendingUndoFocus;
    private (PairedReviewItemViewModel Pair, AlignmentSide Side)? _alignmentDrag;

    public HomePage()
    {
        _focusReturn = new(this);
        ViewModel = App.GetService<HomeViewModel>();
        InitializeComponent();
        _renameHandoff = new(ViewModel, () => App.MainWindow.NavigateToHome("rename"), FocusSentFiles);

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
        ListPanel.InspectMediaInfoRequested += Panel_InspectMediaInfoRequested;
        HomeContentGrid.ContextRequested += HomeContentGrid_ContextRequested;
        UpdateDatasourceMenuAvailability();

        // Wire the notification InfoBar to the NotificationService
        _notificationService = App.GetService<NotificationService>();
        _notificationService.SetInfoBar(NotificationBar);
        ViewModel.SetNotificationService(_notificationService);
        _notificationContentChangedHandler = (_, _) =>
        {
            if (_notificationService.HasActiveNotification)
            {
                _notificationState.ConsumeForOperationNotification();
                HideWelcomeAction();
            }
            UpdateActiveToolContext();
        };

        // Rebuild the presets flyout whenever the collection changes.
        // Store the handler so we can unsubscribe on Unloaded — HomeViewModel is a
        // singleton, so a leaked subscription would keep this page alive forever.
        _presetsChangedHandler = (_, _) => RebuildPresetsFlyout();
        _viewModelPropertyChangedHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(HomeViewModel.ActiveMatchMode))
                UpdateMatchModeVisualState();
            if (e.PropertyName == nameof(HomeViewModel.SelectedPreset))
                RebuildPresetsFlyout();
            if (e.PropertyName == nameof(HomeViewModel.CanEditInput))
                UpdatePresetAvailability();
            UpdateNotificationScope();
            if (e.PropertyName == nameof(HomeViewModel.PrimaryAction))
                UpdatePrimaryCallToAction();
            QueueActiveToolStatus();
        };
        _shellStatusPropertyChangedHandler = (_, _) => QueueActiveToolStatus();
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
        _notificationService.ContentChanged -= _notificationContentChangedHandler;
        _notificationService.ContentChanged += _notificationContentChangedHandler;
        ViewModel.UndoLastCommand.PropertyChanged += UndoLastCommand_PropertyChanged;
        SubscribeToPanelStatus();
        UpdateMatchModeVisualState();
        UpdatePrimaryCallToAction();
        ApplyActiveMode();
        RebuildPresetsFlyout();
        HomeContentGrid.LayoutUpdated -= HomeContentGrid_LayoutUpdated;
        HomeContentGrid.LayoutUpdated += HomeContentGrid_LayoutUpdated;
        _ = ViewModel.RefreshSuggestionServiceAsync();
    }

    private void HomePage_Unloaded(object sender, RoutedEventArgs e)
    {
        _focusReturn.Cancel();
        _pendingUndoFocus = null;
        ViewModel.UndoLastCommand.PropertyChanged -= UndoLastCommand_PropertyChanged;
        ViewModel.Presets.CollectionChanged -= _presetsChangedHandler;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        _notificationService.ContentChanged -= _notificationContentChangedHandler;
        UnsubscribeFromPanelStatus();
        ClearPresetAccelerators();
        HomeContentGrid.LayoutUpdated -= HomeContentGrid_LayoutUpdated;
        EpisodesPanel.ViewModel.DetachFromLiveConfiguration();
    }

    private void HomeContentGrid_LayoutUpdated(object? sender, object e)
    {
        // Template-local AdaptiveTriggers don't run on the ListView item's Grid. Use the
        // window's effective width once; bindings update only when the breakpoint changes.
        if (XamlRoot is { } root)
            ReviewLayout.UpdateWidth(root.Size.Width);
        UpdateHomeContentHeight();
    }

    // Align the stacked proposal with the filename after the 32 DIP checkbox and 8 DIP gap.
    /// <summary>Places artwork beside the proposal, or below the checkbox's glyph when the pair is stacked.</summary>
    public static Thickness ArtworkMargin(bool isWide) => new(8, isWide ? 4 : 31, 0, 2);

    private const int MaximumCachedArtwork = 200;
    private static readonly Dictionary<string, ImageSource> _artwork = new(StringComparer.Ordinal);

    /// <summary>Reuses one decoded poster per address, so a row update never reloads or flickers it.</summary>
    public static ImageSource? ArtworkSource(string? artworkUrl)
    {
        if (!ThumbnailUriPolicy.TryCreateHttpUri(artworkUrl, out var uri))
            return null;
        if (_artwork.TryGetValue(artworkUrl!, out var cached))
            return cached;

        if (_artwork.Count >= MaximumCachedArtwork)
            _artwork.Clear();
        return _artwork[artworkUrl!] = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelHeight = 46,
            UriSource = uri
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        var parameter = e.Parameter as string;
        var isFirstRun = string.Equals(
            parameter,
            "first-run",
            StringComparison.Ordinal);
        SetActiveMode(isFirstRun ? "rename" : parameter);
        if (_notificationState.TryBeginWelcome(
                isFirstRun,
                _activeMode,
                ViewModel.OriginalFiles.Count))
        {
            ShowFirstRunWelcome();
        }

        // History can revert this cached page's batch while it is hidden.
        _ = ViewModel.ReconcileCompletedBatchAsync();
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        if (!e.Cancel)
        {
            _focusReturn.Cancel();
            ClearNotificationForNavigation();
        }

        base.OnNavigatingFrom(e);
    }

    private void ShowFirstRunWelcome()
    {
        AutomationProperties.SetAutomationId(NotificationBar, "HomeNotificationBar");
        NotificationBar.Title = UiText.Get("HomeWelcomeTitle");
        NotificationBar.Message = UiText.Get("HomeWelcomeBYOK");
        NotificationBar.Severity = InfoBarSeverity.Informational;
        NotificationBar.IsClosable = true;
        WelcomeSettingsButton.Visibility = Visibility.Visible;
        NotificationBar.IsOpen = true;
        UpdateActiveToolContext();
    }

    private void HideWelcomeAction()
    {
        WelcomeSettingsButton.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(NotificationBar, "WorkflowGuidanceBar");
    }

    private async void NotificationBar_CloseButtonClick(InfoBar sender, object args)
    {
        var dismissal = _notificationState.BeginWelcomeDismissal();
        _notificationService.Dismiss();
        HideWelcomeAction();
        NotificationBar.IsOpen = false;
        DispatcherQueue.TryEnqueue(UpdateRenameNotification);
        if (dismissal is null)
            return;

        AddFilesButton.Focus(FocusState.Programmatic);
        var persistence = PersistWelcomeDismissalAsync(dismissal.Value);
        await ReportWelcomePersistenceAsync(dismissal.Value, persistence);
    }

    private async void WelcomeSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dismissal = _notificationState.BeginWelcomeDismissal();
        if (dismissal is null)
            return;

        NotificationBar.IsOpen = false;
        HideWelcomeAction();
        var persistence = PersistWelcomeDismissalAsync(dismissal.Value);
        App.GetService<INavigationService>().NavigateTo("settings");
        await ReportWelcomePersistenceAsync(dismissal.Value, persistence);
    }

    private Task<HomeWelcomePersistenceResult> PersistWelcomeDismissalAsync(
        HomeWelcomeDismissal dismissal) =>
        _notificationState.PersistWelcomeDismissalAsync(
            dismissal,
            () => App.GetService<ISettingsRepository>().UpdateAsync(_ => { }));

    private async Task ReportWelcomePersistenceAsync(
        HomeWelcomeDismissal dismissal,
        Task<HomeWelcomePersistenceResult> persistence)
    {
        var result = await persistence;
        if (result.Failure is null)
            return;

        App.GetService<ILogger<HomePage>>().LogWarning(
            result.Failure,
            "Unable to persist first-run welcome dismissal");
        if (result.ShouldReportFailure)
        {
            App.GetService<NotificationService>().ShowWarning(
                UiText.Get("HomeWelcomeDismissalFailed"),
                () => _notificationState.IsDismissalCurrent(dismissal));
        }
    }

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

        var listViewportMinimum = HomePageLayoutMetrics.ListViewportMinimum(
            MeasureFirstReviewRowHeight(),
            isStacked: ViewModel.HasFiles && !ReviewLayout.IsWide);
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
            minimumListArea = FilterPanel.MinimumContentHeight;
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
        NotificationBar.Severity = ViewModel.WorkflowSeverity switch
        {
            HomeWorkflowSeverity.Success => InfoBarSeverity.Success,
            HomeWorkflowSeverity.Warning => InfoBarSeverity.Warning,
            HomeWorkflowSeverity.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
    }

    private void UpdateRenameNotification()
    {
        if (!IsLoaded || !HomeNotificationState.ShouldShowWorkflowGuidance(
                _activeMode, _notificationState.IsWelcomeActive || _notificationService.HasActiveNotification))
            return;

        NotificationBar.Title = ViewModel.WorkflowStepTitle;
        NotificationBar.Message = ViewModel.WorkflowGuidance;
        NotificationBar.IsClosable = false;
        UpdateWorkflowSeverity();
        NotificationBar.IsOpen = true;
    }

    private ResourceDictionary? _matchAccentResources;

    private void UpdatePrimaryCallToAction()
    {
        if (!IsLoaded)
            return;

        Style? accentStyle = null;
        if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(
                "AccentButtonStyle",
                out var resource))
        {
            accentStyle = resource as Style;
        }
        Style? accentSplitStyle = null;
        if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(
                "AccentSplitButtonStyle",
                out var splitResource))
        {
            accentSplitStyle = splitResource as Style;
        }
        var useAccentSplit = ViewModel.PrimaryAction == RenamePrimaryAction.Match;
        // A WinUI dictionary can have only one parent. Scope the state brushes to this button.
        if (useAccentSplit && _matchAccentResources is null)
        {
            _matchAccentResources = new ResourceDictionary
            {
                Source = new Uri("ms-appx:///Styles/AccentSplitButton.xaml")
            };
            MatchPreviewButton.Resources.MergedDictionaries.Add(_matchAccentResources);
        }
        else if (!useAccentSplit && _matchAccentResources is not null)
        {
            MatchPreviewButton.Resources.MergedDictionaries.Remove(_matchAccentResources);
            _matchAccentResources = null;
        }
        AddFilesButton.Style =
            ViewModel.PrimaryAction == RenamePrimaryAction.AddFiles
                ? accentStyle
                : null;
        MatchPreviewButton.Style =
            useAccentSplit
                ? accentSplitStyle
                : null;
        RenameApplyButton.Style =
            ViewModel.PrimaryAction == RenamePrimaryAction.Apply
                ? accentStyle
                : null;
    }

    private void RebuildPresetsFlyout()
    {
        ClearPresetAccelerators();
        PresetsFlyout.Items.Clear();
        var assignedShortcutNumbers = new HashSet<int>();

        foreach (var preset in ViewModel.Presets)
        {
            var isActive = ViewModel.SelectedPreset?.Name == preset.Name;
            var item = new MenuFlyoutItem
            {
                Text = preset.Name,
                Tag = preset,
                Icon = new FontIcon { Glyph = isActive ? "\uE73E" : "\uE762" },
                MinWidth = 280
            };
            item.Resources["MenuFlyoutItemTextTrimming"] =
                TextTrimming.CharacterEllipsis;
            AutomationProperties.SetName(item, item.Text);
            AutomationProperties.SetAutomationId(
                item,
                $"PresetMenu{PresetAutomationId(preset.Name)}");
            var hint = PresetMenuHint(preset, ViewModel.GetDatasourceDisplayName);
            AutomationProperties.SetHelpText(item, hint);
            ToolTipService.SetToolTip(item, $"{preset.Name}\n{hint}");
            var canonicalShortcut =
                Core.Configuration.PresetShortcutPolicy.Canonicalize(
                    preset.KeyboardShortcut);
            if (!string.IsNullOrWhiteSpace(canonicalShortcut))
                item.KeyboardAcceleratorTextOverride = canonicalShortcut;
            if (isActive)
                item.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            item.Click += (s, _) =>
            {
                if (s is MenuFlyoutItem { Tag: Core.Configuration.PresetDefinitionSettings p })
                    ApplyPresetSelection(p);
            };
            PresetsFlyout.Items.Add(item);
            AddPresetAccelerator(preset, assignedShortcutNumbers);
        }

        if (ViewModel.Presets.Count > 0)
        {
            PresetsFlyout.Items.Add(new MenuFlyoutSeparator());

            if (ViewModel.HasActivePreset)
            {
                var clearItem = new MenuFlyoutItem
                {
                    Text = UiText.Get("HomeClearPreset"),
                    Icon = new FontIcon { Glyph = "\uE711" }
                };
                clearItem.Resources["MenuFlyoutItemTextTrimming"] =
                    TextTrimming.CharacterEllipsis;
                AutomationProperties.SetName(clearItem, clearItem.Text);
                SetMenuItemHint(clearItem, UiText.Get("HomeClearPresetHint"));
                clearItem.Click += (_, _) => ViewModel.TrySelectPreset(null);
                PresetsFlyout.Items.Add(clearItem);
            }
        }

        var editItem = new MenuFlyoutItem
        {
            Text = UiText.Get("HomeEditPresets"),
            Icon = new FontIcon { Glyph = "\uE70F" },
            Command = ViewModel.EditPresetsCommand
        };
        editItem.Resources["MenuFlyoutItemTextTrimming"] =
            TextTrimming.CharacterEllipsis;
        AutomationProperties.SetName(editItem, editItem.Text);
        SetMenuItemHint(editItem, UiText.Get("HomeEditPresetsHint"));
        PresetsFlyout.Items.Add(editItem);
        UpdatePresetAvailability();
    }

    private static void SetMenuItemHint(MenuFlyoutItem item, string hint)
    {
        AutomationProperties.SetHelpText(item, hint);
        ToolTipService.SetToolTip(item, hint);
    }

    private void UpdatePresetAvailability()
    {
        foreach (var item in PresetsFlyout.Items.OfType<MenuFlyoutItem>())
            item.IsEnabled = ViewModel.CanEditInput;
    }

    private void AddPresetAccelerator(
        Core.Configuration.PresetDefinitionSettings preset,
        HashSet<int> assignedShortcutNumbers)
    {
        if (!Core.Configuration.PresetShortcutPolicy.TryParseNumber(
                preset.KeyboardShortcut,
                out var number) ||
            !assignedShortcutNumbers.Add(number))
        {
            return;
        }

        var accelerator = new KeyboardAccelerator
        {
            Key = (VirtualKey)((int)VirtualKey.Number1 + number - 1),
            Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift
        };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            if (!KeyboardShortcutPolicy.CanRunRenameCommand(
                    IsRenameModeActive,
                    ViewModel.CanEditInput,
                    IsTextEntryFocused(),
                    App.MainWindow.IsCommandConsoleOpen,
                    App.MainWindow.HasOpenModalDialog()) ||
                ReferenceEquals(ViewModel.SelectedPreset, preset))
            {
                return;
            }

            ApplyPresetSelection(preset);
        };
        KeyboardAccelerators.Add(accelerator);
        _presetAccelerators.Add(accelerator);
    }

    private void ClearPresetAccelerators()
    {
        foreach (var accelerator in _presetAccelerators)
            KeyboardAccelerators.Remove(accelerator);
        _presetAccelerators.Clear();
    }

    private static string PresetAutomationId(string? name) =>
        new((name ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

    private void OpenPresetsFlyout()
    {
        if (PresetsDropDown.XamlRoot is null || PresetsFlyout.IsOpen)
            return;
        PresetsFlyout.ShowAt(PresetsDropDown);
    }

    private void FileActionDropDown_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Alt+Down opens a drop-down, as it does for a ComboBox; the menu then handles arrows, Enter and Esc.
        if (e.Key != VirtualKey.Down || !MainWindow.IsKeyDown(VirtualKey.Menu) ||
            FileActionDropDown.Flyout is not { IsOpen: false } flyout)
            return;
        flyout.ShowAt(FileActionDropDown);
        e.Handled = true;
    }

    // The template draws "..." as a bare glyph at the bar's full height. Give it the same
    // Fluent button chrome, size and hover, pressed, focus and high-contrast states as Add files.
    private void FileMatchingCommandBar_Loaded(object sender, RoutedEventArgs e)
    {
        if (MoreOptionsButton() is not { } more)
            return;
        more.Style = (Style)Resources["CommandBarMoreButtonStyle"];
        more.MinHeight = 32;
        more.Padding = new Thickness(8, 0, 8, 0);
        more.VerticalAlignment = VerticalAlignment.Center;
        if (more.Content is FontIcon ellipsis)
        {
            ellipsis.FontSize = 16;
            ellipsis.ClearValue(HeightProperty);
        }
        var moreOptions = UiText.Get("HomeMoreOptions");
        ToolTipService.SetToolTip(more, moreOptions);
        AutomationProperties.SetName(more, moreOptions);
    }

    // The open states stretch the button to the bar's height; keep its closed size instead.
    private void FileMatchingCommandBar_Opening(object? sender, object e)
    {
        if (MoreOptionsButton() is { ActualHeight: > 0 } more)
            more.Height = more.ActualHeight;
    }

    private void FileMatchingCommandBar_Closed(object? sender, object e) =>
        MoreOptionsButton()?.ClearValue(HeightProperty);

    private Button? MoreOptionsButton() =>
        FindDescendant<Button>(FileMatchingCommandBar, button => button.Name == "MoreButton");

    private void PresetsFlyout_Closed(object? sender, object e)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is null)
            PresetsDropDown.Focus(FocusState.Programmatic);
    }

    private async void RemoveCheckedFilesMenuItem_Click(object sender, RoutedEventArgs e) =>
        await RunBulkRemovalAsync(ViewModel.RemoveCheckedFilesCommand);

    private async void ClearListMenuItem_Click(object sender, RoutedEventArgs e) =>
        await RunBulkRemovalAsync(ViewModel.ClearFilesCommand);

    // The removed rows or the now-disabled Remove button may have had focus. Keep keyboard
    // focus on the page: on the list while rows remain, otherwise on Add files.
    private async Task RunBulkRemovalAsync(IAsyncRelayCommand command)
    {
        if (!command.CanExecute(null))
            return;
        await command.ExecuteAsync(null);
        if (FocusManager.GetFocusedElement(XamlRoot) is not Control { IsEnabled: true })
            (ViewModel.HasFiles ? (Control)PairedReviewList : AddFilesButton).Focus(FocusState.Programmatic);
    }

    private void ApplyPresetSelection(
        Core.Configuration.PresetDefinitionSettings preset)
    {
        if (!ViewModel.TrySelectPreset(preset))
            return;

        ViewModel.StatusMessage = UiText.Format("HomePresetApplied", preset.Name);
    }

    private static string PresetMenuHint(
        Core.Configuration.PresetDefinitionSettings preset,
        Func<string, string> getDatasourceDisplayName)
    {
        var inputFolder = string.IsNullOrWhiteSpace(preset.InputFolder)
            ? UiText.Get("HomeCurrentFolder")
            : preset.InputFolder;
        var provider = getDatasourceDisplayName(preset.Datasource);
        var shortcut = string.IsNullOrWhiteSpace(preset.KeyboardShortcut)
            ? UiText.Get("HomeNoShortcut")
            : preset.KeyboardShortcut;
        var output = !string.IsNullOrWhiteSpace(preset.OutputFolder)
            ? preset.OutputFolder
            : preset.InPlace
                ? UiText.Get("HomeInPlace")
                : UiText.Get("HomeDefaultOutputFolders");
        return UiText.Format("HomePresetMenuHint", inputFolder, provider, output, shortcut);
    }

    private void Page_DragOver(object sender, DragEventArgs e) =>
        SetDropFeedback(e, UiText.Get("HomeAddFilesAndFolders"));

    private void SourceFiles_DragOver(object sender, DragEventArgs e) =>
        SetDropFeedback(e, UiText.Get("HomeDropToAdd"));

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

    private void SetActiveMode(string? mode)
    {
        var nextMode = mode switch
        {
            "episodes" => "episodes",
            "subtitles" => "subtitles",
            "checksums" => "checksums",
            "filter" => "filter",
            "list" => "list",
            _ => "rename"
        };
        if (!string.Equals(nextMode, "rename", StringComparison.Ordinal))
        {
            _notificationState.ScopeToMode(nextMode);
            ClearNotificationForNavigation();
        }

        _activeMode = nextMode;
        ApplyActiveMode();
    }

    private void ApplyActiveMode()
    {
        RenamePanel.Visibility = _activeMode == "rename" ? Visibility.Visible : Visibility.Collapsed;
        EpisodesPanel.Visibility = _activeMode == "episodes" ? Visibility.Visible : Visibility.Collapsed;
        SubtitlesPanel.Visibility = _activeMode == "subtitles" ? Visibility.Visible : Visibility.Collapsed;
        if (_activeMode == "subtitles")
            SubtitlesPanel.ViewModel.RefreshProviderAvailability();
        SfvPanel.Visibility = _activeMode == "checksums" ? Visibility.Visible : Visibility.Collapsed;
        FilterPanel.Visibility = _activeMode == "filter" ? Visibility.Visible : Visibility.Collapsed;
        ListPanel.Visibility = _activeMode == "list" ? Visibility.Visible : Visibility.Collapsed;
        UpdateActiveToolContext();
        if (_activeMode == "episodes")
            EpisodesPanel.NotifyLoadedFilesChanged();
        if (_activeMode == "subtitles")
            SubtitlesPanel.ViewModel.NotifyLoadedFilesChanged();
    }

    private async void EpisodesPanel_RenameHandoffRequested(
        object? sender,
        EpisodesRenameHandoffEventArgs e)
    {
        PageFocusReturn.Request? request = null;
        var firstMatch = await _renameHandoff.SendEpisodesAsync(
            EpisodesPanel.ViewModel, e, () => request = CaptureRenameHandoffFocus());
        if (firstMatch is null)
        {
            _focusReturn.TryRelease(request);
            return;
        }

        QueueRenameHandoffFocus(
            request,
            pair => ReferenceEquals(pair.Review, firstMatch) && pair.IsReviewMatched,
            RenameApplyButton);
    }

    private PageFocusReturn.Request? CaptureRenameHandoffFocus() =>
        XamlRoot is null ? null : _focusReturn.Capture();

    private void QueueRenameHandoffFocus(
        PageFocusReturn.Request? request,
        Func<PairedReviewItemViewModel, bool> matches,
        Control fallback)
    {
        if (request is null)
            return;

        if (!DispatcherQueue.TryEnqueue(FocusRow))
            _focusReturn.TryRelease(request);

        void FocusRow()
        {
            if (!_focusReturn.TryRelease(request) ||
                !IsLoaded || !IsRenameModeActive || ViewModel.IsProcessing ||
                !ReferenceEquals(Frame?.Content, this) ||
                XamlRoot is not { } root || !ReferenceEquals(root.Content, request.Root) ||
                !request.Policy.ShouldFocusHandoff(
                    request.InitialFocus,
                    FocusManager.GetFocusedElement(root),
                    App.MainWindow.IsCommandConsoleOpen,
                    App.MainWindow.HasOpenModalDialog()))
            {
                return;
            }

            var row = ViewModel.PairedReviewRows.FirstOrDefault(matches);
            if (row is null)
                return;

            if (ViewModel.VisiblePairedReviewRows.Contains(row))
            {
                PairedReviewList.ScrollIntoView(row);
                PairedReviewList.UpdateLayout();
                if (PairedReviewList.ContainerFromItem(row) is ListViewItem item &&
                    ReferenceEquals(item.Content, row) && item.Focus(FocusState.Programmatic))
                    return;
            }

            if (_focusReturn.CanReceiveFocus(fallback))
                fallback.Focus(FocusState.Programmatic);
        }
    }

    // A chip toggles itself before Click. Pin every chip to the one active filter, including
    // a second click on the active chip, which must not leave the group without a pressed chip.
    private void ReviewFilterChip_Click(object sender, RoutedEventArgs args)
    {
        if (sender is ToggleButton { Tag: string tag } &&
            Enum.TryParse<ReviewRowFilter>(tag, out var filter))
        {
            ViewModel.SetReviewRowFilter(filter);
        }

        ReviewFilterAllChip.IsChecked = ViewModel.IsAllReviewFilter;
        ReviewFilterReadyChip.IsChecked = ViewModel.IsReadyReviewFilter;
        ReviewFilterNeedsReviewChip.IsChecked = ViewModel.IsNeedsReviewFilter;
    }

    private void FilterPanel_UseLoadedRenameFilesRequested(object? sender, EventArgs e)
    {
        FilterPanel.ViewModel.UseLoadedRenameFiles(
            ViewModel.OriginalFiles.Select(file => file.FilePath));
    }

    private void FilterPanel_SendFilteredFilesRequested(object? sender, EventArgs e) =>
        _renameHandoff.SendFiltered(FilterPanel.ViewModel);

    private void FocusSentFiles(IReadOnlySet<string> selectedPaths)
    {
        QueueRenameHandoffFocus(
            CaptureRenameHandoffFocus(),
            pair => pair.Source is { IsSelected: true } file && selectedPaths.Contains(file.FilePath),
            MatchPreviewButton);
    }

    private void PairedReviewList_KeyDown(object sender, KeyRoutedEventArgs args)
    {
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
                if (args.Key == VirtualKey.Delete)
                {
                    // Ctrl+Delete and Ctrl+Shift+Delete are the bulk removal shortcuts.
                    if (MainWindow.IsKeyDown(VirtualKey.Control))
                        return;
                    RemovePair(pair.Key);
                    PairedReviewList.Focus(FocusState.Programmatic);
                    args.Handled = true;
                    return;
                }
                if (args.Key != VirtualKey.Space)
                    return;
                if (!pair.CanChangeInclusion)
                    return;
                pair.IsIncluded = !pair.IsIncluded;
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

    private async void SuggestMatch_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: PairedReviewItemViewModel pair } button ||
            pair.Review is not { } row ||
            !ViewModel.SuggestMatchCommand.CanExecute(row))
        {
            return;
        }

        var request = _focusReturn.Capture(button);
        await ViewModel.SuggestMatchCommand.ExecuteAsync(row);
        RestoreReviewFocus(request, pair);
    }

    private async void MatchPreviewButton_Click(
        SplitButton sender,
        SplitButtonClickEventArgs args) =>
        await RunMatchWithFocusReturnAsync();

    private async Task RunMatchWithFocusReturnAsync(bool isShortcut = false)
    {
        if (!ViewModel.MatchCommand.CanExecute(null))
        {
            ViewModel.StatusMessage = ViewModel.WorkflowGuidance;
            return;
        }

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
        RestoreReviewFocus(request, shortcut: shortcut,
            cancelledPath: isShortcut ? null : ViewModel.LastCancelledMatchPath);
    }

    private static string ReviewControlId(Control control) =>
        FocusReturnPolicy.ResolveFocusIdentity(AutomationProperties.GetAutomationId(control), control.Name);

    // Click captures the invoker before the bound command disables the button.
    // Keep the binding as the sole executor; Ctrl+Z observes the same completion.
    private void RevertBatchButton_Click(object sender, RoutedEventArgs args) =>
        _pendingUndoFocus = _focusReturn.Capture(RevertBatchButton);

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
        ReviewShortcutOrigin? shortcut = null,
        string? cancelledPath = null) =>
        _focusReturn.Queue(request, () =>
        {
            if (!IsRenameModeActive)
                return [];

            // Preview additions run on the dispatcher before this low-priority return.
            if (cancelledPath is not null)
                affectedRow = ReviewShortcutOrigin.FindByCurrentPath(
                    ViewModel.PairedReviewRows.Where(pair => pair.CanChooseMatch), cancelledPath);

            Control? invoker;
            if (shortcut is not null)
            {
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
                        : FocusReturnPolicy.IsReviewFallback(affectedRow, AutomationProperties.GetAutomationId(child))) &&
                    _focusReturn.CanReceiveFocus(child));
            if (target is not null)
                return target;

            if (shortcut is null && affectedRow is { CanResolveConflict: true })
                return container;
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
        if (TryGetReviewPair(sender, out var pair) &&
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

    private async void AutoNumberReviewedUnit_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair) &&
            pair.Review is { } row &&
            ViewModel.AutoNumberReviewedUnitCommand.CanExecute(row))
        {
            await ViewModel.AutoNumberReviewedUnitCommand.ExecuteAsync(row);
            PairedReviewList.Focus(FocusState.Programmatic);
        }
    }

    private async void ReplaceReviewedUnit_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair) &&
            pair.Review is { } row &&
            ViewModel.ReplaceReviewedUnitCommand.CanExecute(row))
        {
            var operation = ViewModel.ReplaceReviewedUnitCommand.ExecuteAsync(row);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ViewModel.BatchProgress.IsRunning)
                    CancelBatchButton.Focus(FocusState.Programmatic);
            });
            await operation;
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
                if (ViewModel.HasReviewRows || IsWithinReviewRegion())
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
                if (IsRenameModeActive && TryRemoveFocusedPair())
                    args.Handled = true;
                break;

            case VirtualKey.Delete when sender.Modifiers == VirtualKeyModifiers.Control:
                if (!IsRenameModeActive)
                    return;
                args.Handled = true;
                if (canRunRenameCommand(ViewModel.RemoveCheckedFilesCommand.CanExecute(null)))
                    await RunBulkRemovalAsync(ViewModel.RemoveCheckedFilesCommand);
                break;

            case VirtualKey.Delete when
                sender.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift):
                if (!IsRenameModeActive)
                    return;
                args.Handled = true;
                if (canRunRenameCommand(ViewModel.ClearFilesCommand.CanExecute(null)))
                    await RunBulkRemovalAsync(ViewModel.ClearFilesCommand);
                break;

            case VirtualKey.Z when sender.Modifiers == VirtualKeyModifiers.Control:
                if (IsRenameModeActive && ViewModel.UndoLastCommand.CanExecute(null))
                {
                    _pendingUndoFocus = _focusReturn.Capture(RevertBatchButton, isShortcut: true);
                    ViewModel.UndoLastCommand.Execute(null);
                }
                else if (IsRenameModeActive && !ViewModel.ShellIsBusy)
                    ViewModel.StatusMessage = UiText.Get("HomeNothingToRevert");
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
                    OpenPresetsFlyout();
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

    private bool IsRenameModeActive => _activeMode == "rename";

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
        return _activeMode switch
        {
            "episodes" => EpisodesPanel.ViewModel,
            "subtitles" => SubtitlesPanel.ViewModel,
            "checksums" => SfvPanel.ViewModel,
            "filter" => FilterPanel.ViewModel,
            "list" => ListPanel.ViewModel,
            _ => ViewModel
        };
    }

    private string ActivePanelLabel()
    {
        return _activeMode switch
        {
            "episodes" => UiText.Get("HomePanelEpisodes"),
            "subtitles" => UiText.Get("HomePanelSubtitles"),
            "checksums" => UiText.Get("HomePanelChecksums"),
            "filter" => UiText.Get("HomePanelFilter"),
            "list" => UiText.Get("HomePanelList"),
            _ => UiText.Get("HomePanelRename")
        };
    }

    private void UpdateActiveToolContext()
    {
        var renameVisibility = IsRenameModeActive ? Visibility.Visible : Visibility.Collapsed;
        PresetsPanel.Visibility = renameVisibility;
        FileMatchingCommandBar.Visibility = renameVisibility;
        RenameBatchProgressArea.Visibility = renameVisibility;
        RenameModeSummary.Visibility = renameVisibility;
        UpdateActiveToolStatus();
        UpdateHomeContentHeight();
    }

    // Adding a file raises about a dozen view-model notifications. Refresh the shell status once
    // per dispatcher turn so a bulk load doesn't rebuild it thousands of times on the UI thread.
    private void QueueActiveToolStatus()
    {
        if (_activeToolStatusQueued)
            return;

        _activeToolStatusQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _activeToolStatusQueued = false;
            UpdateActiveToolStatus();
        });
        if (!_activeToolStatusQueued)
            UpdateActiveToolStatus();
    }

    private void UpdateActiveToolStatus()
    {
        if (!IsLoaded)
            return;

        UpdateRenameNotification();
        var provider = ActivePanelStatusProvider();
        var panelName = ActivePanelLabel();
        // Rename owns its messages in the InfoBar. Keep only counts and busy state in the footer.
        App.MainWindow.UpdateShellStatus(
            panelName,
            IsRenameModeActive ? string.Empty : provider.ShellStatusMessage,
            provider.ShellStatusMetrics,
            provider.ShellCompactStatusMetrics,
            provider.ShellHasLoadedItems,
            !IsRenameModeActive && provider.ShellStatusIsError,
            provider.ShellIsBusy);
        // The Rename InfoBar announces when work starts; settled status is announced separately
        // because the InfoBar stays open and does not speak in-place content changes.
        if (!_statusAnnouncementPolicy.TryGetAnnouncement(
                provider,
                provider.ShellIsBusy,
                provider.ShellIsLoading || IsRenameModeActive,
                provider.ShellStatusMessage,
                out var announcement))
        {
            return;
        }

        if (IsRenameModeActive)
            AnnounceRenameStatus(announcement);
        else
            App.MainWindow.AnnounceShellStatus(announcement);
    }

    private void AnnounceRenameStatus(string announcement)
    {
        if (!NotificationBar.IsLoaded || !NotificationBar.IsOpen)
            return;

        FrameworkElementAutomationPeer.CreatePeerForElement(NotificationBar)
            ?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent,
                announcement,
                "MediaMatch.RenameStatus");
    }

    private void UpdateNotificationScope()
    {
        if (!_notificationState.ConsumeForWorkflowStart(ViewModel.OriginalFiles.Count))
            return;

        NotificationBar.IsOpen = false;
        HideWelcomeAction();
    }

    private void ClearNotificationForNavigation()
    {
        _notificationState.ScopeToMode("non-rename");
        _notificationService.Dismiss();
        NotificationBar.IsOpen = false;
        HideWelcomeAction();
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

    private void SelectAllIncludedFiles_Click(object sender, RoutedEventArgs e)
    {
        var selectAll = ViewModel.AreAllRowsIncluded != true;
        ViewModel.SetIncludedFilesSelected(selectAll);
        if (sender is CheckBox checkBox)
            checkBox.IsChecked = ViewModel.AreAllRowsIncluded;
    }

    private void RemovePair_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PairedReviewItemViewModel pair })
            return;

        RemovePair(pair.Key);
        PairedReviewList.Focus(FocusState.Programmatic);
    }

    private void RemoveContextPair_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string { Length: > 0 } key })
            return;

        RemovePair(key);
        PairedReviewList.Focus(FocusState.Programmatic);
    }

    private void RemovePair(string key)
    {
        if (ViewModel.RemoveSelectedCommand.CanExecute(key))
            ViewModel.RemoveSelectedCommand.Execute(key);
    }

    private bool TryRemoveFocusedPair()
    {
        for (var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
             element is not null;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is not ListViewItem { Content: PairedReviewItemViewModel pair })
                continue;

            RemovePair(pair.Key);
            PairedReviewList.Focus(FocusState.Programmatic);
            return true;
        }

        return false;
    }

    private void PairedReviewRow_PointerEntered(
        object sender,
        PointerRoutedEventArgs e) =>
        SetRemoveButtonOpacity(sender as DependencyObject, 1);

    private void PairedReviewRow_PointerExited(
        object sender,
        PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject row &&
            !RowContainsFocus(row))
        {
            SetRemoveButtonOpacity(row, 0);
        }
    }

    private void PairedReviewRow_GotFocus(object sender, RoutedEventArgs e) =>
        SetRemoveButtonOpacity(sender as DependencyObject, 1);

    private void PairedReviewRow_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject row)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!RowContainsFocus(row))
                    SetRemoveButtonOpacity(row, 0);
            });
        }
    }

    private bool RowContainsFocus(DependencyObject row)
    {
        for (var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
             focused is not null;
             focused = VisualTreeHelper.GetParent(focused))
        {
            if (ReferenceEquals(focused, row))
                return true;
        }

        return false;
    }

    private static void SetRemoveButtonOpacity(DependencyObject? root, double opacity)
    {
        if (root is null)
            return;

        FindDescendant<Button>(
            root,
            child => AutomationProperties.GetAutomationId(child) ==
                "RemovePairedFileButton")?.Opacity = opacity;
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
                menu.Items.OfType<MenuFlyoutItem>()
                    .Any(item => item.Tag is string { Length: > 0 } or SfvFileItemViewModel))
            {
                args.Handled = true;
                menu.ShowAt(target);
            }
            return;
        }
    }

    private async void EditRenameFileFormat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PairedReviewItemViewModel row } ||
            !ViewModel.PairedReviewRows.Contains(row) || string.IsNullOrWhiteSpace(row.CurrentPath))
        {
            _notificationService.ShowWarning(UiText.Get("HomeRowGone"));
            return;
        }

        // Let the dialog restore the invoking row, not the transient menu item.
        if (PairedReviewList.ContainerFromItem(row) is ListViewItem item)
            item.Focus(FocusState.Keyboard);
        await ViewModel.EditFormatCoreAsync(row.CurrentPath);
    }

    private async void InspectMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string { Length: > 0 } filePath })
            await ShowMediaInfoInspectorAsync(filePath);
    }

    // Availability is read when the menu opens, from the same rules each command checks.
    private void PairedReviewRowMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout { Target: FrameworkElement { DataContext: PairedReviewItemViewModel pair } } menu)
            return;

        var actions = ViewModel.GetRowActionAvailability(pair);
        foreach (var item in menu.Items.OfType<MenuFlyoutItem>())
        {
            var enabled = AutomationProperties.GetAutomationId(item) switch
            {
                "EditMatchRowMenuItem" => actions.EditMatch,
                "EditDestinationFilenameRowMenuItem" => actions.EditDestination,
                "RematchReviewRowMenuItem" => actions.Rematch,
                "MoveReviewRowUpMenuItem" => actions.MoveUp,
                "MoveReviewRowDownMenuItem" => actions.MoveDown,
                "RevealReviewRowMenuItem" => actions.Reveal,
                "RemovePairedFileMenuItem" => actions.Remove,
                _ => item.IsEnabled
            };
            item.IsEnabled = enabled;
        }
    }

    private async void EditMatch_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair))
            await RunRowActionAsync(pair, pair.Review, ViewModel.EditMatchCommand);
    }

    private async void EditDestinationFilename_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair))
            await RunRowActionAsync(pair, pair.Review, ViewModel.EditReviewDestinationCommand);
    }

    private async void RematchRow_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair))
            await RunRowActionAsync(pair, pair.Review, ViewModel.RematchRowCommand);
    }

    private async void MoveRowUp_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair))
            await RunRowActionAsync(pair, pair.Source, ViewModel.MoveReviewRowUpCommand);
    }

    private async void MoveRowDown_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair))
            await RunRowActionAsync(pair, pair.Source, ViewModel.MoveReviewRowDownCommand);
    }

    private async void RevealInExplorer_Click(object sender, RoutedEventArgs args)
    {
        if (TryGetReviewPair(sender, out var pair))
            await RunRowActionAsync(pair, pair.Source ?? pair.Review, ViewModel.RevealReviewRowCommand);
    }

    private void PairedReviewRowAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!IsRenameModeActive ||
            IsTextEntryFocused() ||
            App.MainWindow.IsCommandConsoleOpen ||
            App.MainWindow.HasOpenModalDialog() ||
            FindFocusedPair() is not { } pair)
        {
            return;
        }

        args.Handled = true;
        if (sender.Key is VirtualKey.Up or VirtualKey.Down && FindFocusedSide(pair) is { } side)
        {
            _ = MoveAlignedAsync(
                pair, ViewModel.GetAlignedNeighbour(pair, sender.Key == VirtualKey.Up ? -1 : 1), side);
            return;
        }

        _ = sender.Key switch
        {
            VirtualKey.Up => RunRowActionAsync(pair, pair.Source, ViewModel.MoveReviewRowUpCommand),
            VirtualKey.Down => RunRowActionAsync(pair, pair.Source, ViewModel.MoveReviewRowDownCommand),
            VirtualKey.F2 => RunRowActionAsync(pair, pair.Review, ViewModel.EditReviewDestinationCommand),
            _ => Task.CompletedTask
        };
    }

    // After a handoff from Episodes, focus inside a card selects the side that Alt+Up and Alt+Down move.
    private AlignmentSide? FindFocusedSide(PairedReviewItemViewModel pair)
    {
        if (!ViewModel.IsAligned) return null;
        for (var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
             element is not null and not ListViewItem;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is Grid { Tag: "source" })
                return pair.CanMoveSource ? AlignmentSide.Source : null;
            if (element is Grid { Tag: "review" })
                return pair.CanMoveEpisode ? AlignmentSide.Episode : null;
        }

        // A row without a file has only its episode to move.
        return pair.IsEpisodeWithoutFile ? AlignmentSide.Episode : null;
    }

    private void AlignmentMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout { Target: FrameworkElement { DataContext: PairedReviewItemViewModel pair } } menu)
            return;
        foreach (var item in menu.Items.OfType<MenuFlyoutItem>())
        {
            var id = AutomationProperties.GetAutomationId(item);
            item.IsEnabled = ViewModel.CanMoveAligned(
                pair,
                ViewModel.GetAlignedNeighbour(pair, id.EndsWith("UpMenuItem", StringComparison.Ordinal) ? -1 : 1),
                id.StartsWith("MoveSource", StringComparison.Ordinal) ? AlignmentSide.Source : AlignmentSide.Episode);
        }
    }

    private void MoveSourceUp_Click(object sender, RoutedEventArgs e) => MoveSide(sender, -1, AlignmentSide.Source);

    private void MoveSourceDown_Click(object sender, RoutedEventArgs e) => MoveSide(sender, 1, AlignmentSide.Source);

    private void MoveEpisodeUp_Click(object sender, RoutedEventArgs e) => MoveSide(sender, -1, AlignmentSide.Episode);

    private void MoveEpisodeDown_Click(object sender, RoutedEventArgs e) => MoveSide(sender, 1, AlignmentSide.Episode);

    private void MoveSide(object sender, int offset, AlignmentSide side)
    {
        if (TryGetReviewPair(sender, out var pair))
            _ = MoveAlignedAsync(pair, ViewModel.GetAlignedNeighbour(pair, offset), side);
    }

    private async Task MoveAlignedAsync(
        PairedReviewItemViewModel pair,
        PairedReviewItemViewModel? destination,
        AlignmentSide side)
    {
        if (destination is null || !ViewModel.CanMoveAligned(pair, destination, side))
        {
            ViewModel.StatusMessage = ViewModel.ShellIsBusy
                ? UiText.Get("HomeWaitAndRetry")
                : UiText.Format("HomeRowActionUnavailable", pair.IsEpisodeWithoutFile
                    ? pair.DisplayDestinationFileName
                    : pair.CurrentFileName);
            return;
        }

        // The rows are rebuilt around the move, so keep focus in the list until the row is known.
        if (PairedReviewList.ContainerFromItem(pair) is ListViewItem container)
            container.Focus(FocusState.Programmatic);
        var key = await ViewModel.MoveAlignedAsync(pair, destination, side) ?? pair.Key;
        FocusRowByKey(key, side == AlignmentSide.Source ? "MoveSourceButton" : "MoveEpisodeButton");
    }

    private void AlignmentCard_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: PairedReviewItemViewModel pair, Tag: string tag } ||
            !ViewModel.IsAligned || ViewModel.ShellIsBusy)
        {
            args.Cancel = true;
            return;
        }

        _alignmentDrag = (pair, tag == "source" ? AlignmentSide.Source : AlignmentSide.Episode);
        // The private format keeps other apps and the add-files drop target from accepting this drag.
        args.Data.SetData("MediaMatch.AlignmentSide", tag);
        args.Data.RequestedOperation = DataPackageOperation.Move;
        args.AllowedOperations = DataPackageOperation.Move;
    }

    private void AlignmentCard_DropCompleted(UIElement sender, DropCompletedEventArgs args) => _alignmentDrag = null;

    // File drops keep bubbling to the list, which adds them.
    private void PairedReviewRow_DragOver(object sender, DragEventArgs e)
    {
        if (_alignmentDrag is not { } drag) return;
        e.Handled = true;
        var canMove = sender is FrameworkElement { DataContext: PairedReviewItemViewModel destination } &&
            ViewModel.CanMoveAligned(drag.Pair, destination, drag.Side);
        e.AcceptedOperation = canMove ? DataPackageOperation.Move : DataPackageOperation.None;
        e.DragUIOverride.IsCaptionVisible = canMove;
        if (canMove)
            e.DragUIOverride.Caption = UiText.Get("HomeAlignmentDropHere");
    }

    private void PairedReviewRow_Drop(object sender, DragEventArgs e)
    {
        if (_alignmentDrag is not { } drag) return;
        e.Handled = true;
        _alignmentDrag = null;
        if (sender is FrameworkElement { DataContext: PairedReviewItemViewModel destination } &&
            ViewModel.CanMoveAligned(drag.Pair, destination, drag.Side))
        {
            e.AcceptedOperation = DataPackageOperation.Move;
            _ = MoveAlignedAsync(drag.Pair, destination, drag.Side);
        }
    }

    private PairedReviewItemViewModel? FindFocusedPair()
    {
        for (var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
             element is not null;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is ListViewItem { Content: PairedReviewItemViewModel pair })
                return pair;
        }

        return null;
    }

    // Commands resolve their own target from the invoking row; unavailable actions explain why.
    private async Task RunRowActionAsync(
        PairedReviewItemViewModel pair,
        FileItemViewModel? row,
        IRelayCommand<FileItemViewModel?> command)
    {
        if (!ViewModel.PairedReviewRows.Contains(pair) || !command.CanExecute(row))
        {
            ViewModel.StatusMessage = ViewModel.ShellIsBusy
                ? UiText.Get("HomeWaitAndRetry")
                : UiText.Format("HomeRowActionUnavailable", pair.CurrentFileName);
            return;
        }

        // Dialogs restore focus to the invoking row, not to the transient menu item.
        var key = pair.Key;
        if (PairedReviewList.ContainerFromItem(pair) is ListViewItem container)
            container.Focus(FocusState.Programmatic);
        if (command is IAsyncRelayCommand<FileItemViewModel?> asyncCommand)
            await asyncCommand.ExecuteAsync(row);
        else
            command.Execute(row);
        FocusRowByKey(key);
    }

    private void FocusRowByKey(string key, string? controlId = null)
    {
        if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsLoaded || !IsRenameModeActive || XamlRoot is null ||
                    App.MainWindow.HasOpenModalDialog())
                {
                    return;
                }

                var row = ViewModel.PairedReviewRows.FirstOrDefault(pair =>
                    string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase));
                // A row the active filter now hides cannot take focus; the list keeps it instead.
                if (row is not null && ViewModel.VisiblePairedReviewRows.Contains(row))
                {
                    PairedReviewList.ScrollIntoView(row);
                    PairedReviewList.UpdateLayout();
                    if (PairedReviewList.ContainerFromItem(row) is ListViewItem item &&
                        ReferenceEquals(item.Content, row) &&
                        (controlId is not null &&
                         FindDescendant<Control>(
                             item,
                             element => AutomationProperties.GetAutomationId(element) == controlId) is { } control &&
                         control.Focus(FocusState.Keyboard) ||
                         item.Focus(FocusState.Programmatic)))
                    {
                        return;
                    }
                }

                PairedReviewList.Focus(FocusState.Programmatic);
            }))
        {
            PairedReviewList.Focus(FocusState.Programmatic);
        }
    }

    private bool TryGetReviewPair(
        object sender,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
        out PairedReviewItemViewModel? pair)
    {
        pair = sender is FrameworkElement { Tag: string { Length: > 0 } key }
            ? ViewModel.PairedReviewRows.FirstOrDefault(row =>
                string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase))
            : null;
        return pair is not null;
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
internal sealed class RenamePanelHandoff(
    HomeViewModel viewModel,
    Action showRename,
    Action<IReadOnlySet<string>>? focusFiles = null)
{
    private string Busy { get; } = UiText.Get("HomeRenameBusy");
    private string Unavailable { get; } = UiText.Get("HomeFilesUnavailable");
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

    internal async Task<FileItemViewModel?> SendEpisodesAsync(
        EpisodesPanelViewModel panel,
        EpisodesRenameHandoffEventArgs handoff,
        Action? captureFocus = null)
    {
        if (handoff.LoadedFiles.Count == 0)
            return null;

        if (!ViewModel.CanSendEpisodes)
        {
            panel.StatusMessage = Busy;
            return null;
        }

        var preview = ViewModel.PreviewEpisodesHandoffAsync(handoff);
        if (ReferenceEquals(panel.StatusMessage, Busy))
            panel.StatusMessage = string.Empty;
        showRename();
        captureFocus?.Invoke();
        return await preview;
    }

    internal void SendFiltered(FilterPanelViewModel panel)
    {
        var paths = panel.GetFilteredFilePaths();
        if (paths.Count == 0)
        {
            panel.StatusMessage = UiText.Get("HomeNoFilteredFiles");
            return;
        }

        if (SendFilesToRename(paths, filtered: true) is { } refusal)
            panel.StatusMessage = refusal;
        else if (ReferenceEquals(panel.StatusMessage, Busy) || ReferenceEquals(panel.StatusMessage, Unavailable))
            panel.StatusMessage = string.Empty;
    }

    internal void SendList(object? sender, ListRenameHandoffEventArgs e) =>
        e.Refusal = SendFilesToRename(e.FilePaths, filtered: false);

    private string? SendFilesToRename(
        IReadOnlyCollection<string> paths,
        bool filtered)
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

            return (filtered, addedCount) switch
            {
                (true, 0) when paths.Count == 1 => UiText.Get("HomeSelectedFilteredFile"),
                (true, 0) => UiText.Format("HomeSelectedFilteredFiles", paths.Count),
                (false, 0) when paths.Count == 1 => UiText.Get("HomeSelectedListFile"),
                (false, 0) => UiText.Format("HomeSelectedListFiles", paths.Count),
                (true, 1) => UiText.Get("HomeSentFilteredFile"),
                (true, _) => UiText.Format("HomeSentFilteredFiles", addedCount),
                (false, 1) => UiText.Get("HomeSentListFile"),
                (false, _) => UiText.Format("HomeSentListFiles", addedCount)
            };
        });
        if (!accepted) return Unavailable;
        showRename();
        focusFiles?.Invoke(selectedPaths);
        return null;
    }
}
