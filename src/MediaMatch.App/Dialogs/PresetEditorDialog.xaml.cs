using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Providers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for creating or editing a preset definition.
/// </summary>
public sealed partial class PresetEditorDialog : ContentDialog
{
    private readonly IDialogService _dialogService;
    private readonly IExpressionEngine _expressionEngine;
    private bool _editExpressionPending;
    private readonly List<(
        string SelectionValue,
        RadioMenuFlyoutItem Control)> _datasourceControls = [];

    public PresetEditorViewModel ViewModel { get; }

    /// <summary>The resulting preset after the dialog is closed via Save.</summary>
    public PresetDefinitionSettings Preset => ViewModel.ToPreset();

    /// <summary>
    /// Creates a new preset editor dialog.
    /// Pass an existing preset to edit, or null to create a new one.
    /// </summary>
    public PresetEditorDialog(
        PresetDefinitionSettings? existingPreset = null,
        IEnumerable<string>? existingPresetNames = null)
        : this(
            existingPreset,
            existingPresetNames,
            App.GetService<IDialogService>(),
            App.GetService<IExpressionEngine>(),
            App.GetService<MediaMatch.Core.Services.IMediaProviderRegistry>())
    {
    }

    public PresetEditorDialog(
        PresetDefinitionSettings? existingPreset,
        IEnumerable<string>? existingPresetNames,
        IDialogService dialogService,
        IExpressionEngine expressionEngine,
        MediaMatch.Core.Services.IMediaProviderRegistry? providerRegistry = null,
        IEnumerable<string?>? existingPresetShortcuts = null,
        string? originalShortcut = null)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(expressionEngine);
        _dialogService = dialogService;
        _expressionEngine = expressionEngine;
        ViewModel = new PresetEditorViewModel(
            existingPresetNames,
            existingPreset?.Name,
            expressionEngine,
            providerRegistry,
            existingPresetShortcuts,
            originalShortcut);
        InitializeComponent();
        Opened += (_, _) =>
        {
            UpdateEditorViewport();
            XamlRoot.Changed += XamlRoot_Changed;
        };
        Closed += (_, _) => XamlRoot.Changed -= XamlRoot_Changed;
        BuildDatasourceFlyout();
        AutomationProperties.GetDescribedBy(PresetNameTextBox)
            .Add(PresetNameValidationInfoBar);
        AutomationProperties.GetDescribedBy(RenamePatternTextBox)
            .Add(PresetExpressionValidationMessage);
        AutomationProperties.GetDescribedBy(RenamePatternTextBox)
            .Add(PresetExpressionValidationError);
        AutomationProperties.GetDescribedBy(PresetKeyboardShortcutComboBox)
            .Add(PresetShortcutValidationMessage);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(
                    PresetEditorViewModel.RenamePatternValidationMessage))
            {
                AnnounceExpressionValidationChange();
            }
            if (e.PropertyName == nameof(
                    PresetEditorViewModel.KeyboardShortcutValidationMessage))
            {
                AnnounceShortcutValidationChange();
            }
            if (e.PropertyName == nameof(PresetEditorViewModel.SelectedDatasourceIndex))
                UpdateDatasourceChecks();
        };

        if (existingPreset is not null)
        {
            Title = "Edit Preset";
            ViewModel.LoadFromPreset(existingPreset);
        }
        else
        {
            Title = "New Preset";
        }

        UpdateDatasourceChecks();
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) =>
        UpdateEditorViewport();

    private void UpdateEditorViewport()
    {
        // Keep the form as the only scrolling surface. Reserve space for the title,
        // padding, Save/Cancel row and outer clearance even at the dialog height cap.
        const double dialogMaxHeight = 756;
        const double chromeAndClearance = 216;
        PresetEditorScrollViewer.MaxHeight = Math.Max(120,
            Math.Min(XamlRoot.Size.Height, dialogMaxHeight) - chromeAndClearance);
    }

    private void BuildDatasourceFlyout()
    {
        var automatic = CreateDatasourceControl(
            ViewModel.AutomaticDatasource.SelectionValue,
            ViewModel.AutomaticDatasource.Text);
        PresetDatasourceFlyout.Items.Add(automatic.Control);
        PresetDatasourceFlyout.Items.Add(new MenuFlyoutSeparator());

        foreach (var (kind, label, automationId) in new[]
                 {
                     (MediaKinds.TvEpisode, "TV Episodes", "PresetDatasourceTvEpisodesCategory"),
                     (MediaKinds.Movie, "Movies", "PresetDatasourceMoviesCategory"),
                     (MediaKinds.Anime, "Anime", "PresetDatasourceAnimeCategory")
                 })
        {
            var entries = ViewModel.DatasourcePresetItems
                .Where(item => item.RequiredKind == kind)
                .ToArray();
            if (entries.Length == 0)
                continue;

            var category = new MenuFlyoutSubItem
            {
                Text = label
            };
            AutomationProperties.SetName(category, label);
            AutomationProperties.SetAutomationId(category, automationId);
            foreach (var entry in entries)
            {
                var control = CreateDatasourceControl(
                    entry.SelectionValue,
                    entry.Text);
                AutomationProperties.SetAutomationId(control.Control, entry.AutomationId);
                category.Items.Add(control.Control);
            }
            PresetDatasourceFlyout.Items.Add(category);
        }
    }

    private (string SelectionValue, RadioMenuFlyoutItem Control)
        CreateDatasourceControl(string selectionValue, string text)
    {
        var control = new RadioMenuFlyoutItem
        {
            Text = text,
            GroupName = "PresetDatasource",
            Command = ViewModel.SelectDatasourceCommand,
            CommandParameter = selectionValue
        };
        AutomationProperties.SetName(control, text);
        var item = (selectionValue, control);
        _datasourceControls.Add(item);
        return item;
    }

    private void UpdateDatasourceChecks()
    {
        foreach (var (selectionValue, control) in _datasourceControls)
            control.IsChecked = ViewModel.IsDatasourceSelected(selectionValue);
    }

    public async Task<ContentDialogResult> ShowManagedAsync(
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await _dialogService.ShowAsync(this);
            cancellationToken.ThrowIfCancellationRequested();

            if (!TakeEditExpressionPending())
                return result;

            var expressionDialog = new ExpressionEditorDialog(
                _expressionEngine,
                ViewModel.RenamePattern,
                applyMode: true);
            var expressionResult = await _dialogService.ShowAsync(expressionDialog);
            cancellationToken.ThrowIfCancellationRequested();

            if (expressionDialog.ViewModel.TryGetAppliedExpression(
                    expressionResult == ContentDialogResult.Primary,
                    out var expression))
            {
                ViewModel.RenamePattern = expression;
            }
        }
    }

    private bool TakeEditExpressionPending()
    {
        var pending = _editExpressionPending;
        _editExpressionPending = false;
        return pending;
    }

    private void EditExpression_Click(object sender, RoutedEventArgs e)
    {
        _editExpressionPending = true;
        Hide();
    }

    private void AnnounceExpressionValidationChange()
    {
        if (ViewModel.HasRenamePatternValidationError)
        {
            LiveRegionAnnouncer.Raise(
                PresetExpressionValidationError,
                ViewModel.RenamePatternValidationMessage);
            return;
        }

        LiveRegionAnnouncer.Raise(
            PresetExpressionValidationMessage,
            ViewModel.RenamePatternValidationMessage);
    }

    private void AnnounceShortcutValidationChange() =>
        LiveRegionAnnouncer.Raise(
            PresetShortcutValidationMessage,
            ViewModel.KeyboardShortcutValidationMessage);

    public static Visibility BoolToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility InverseBoolToVisibility(bool value) =>
        value ? Visibility.Collapsed : Visibility.Visible;

    public static string DatasourceAutomationName(string? datasource) =>
        $"Datasource: {datasource ?? "Automatic (Smart)"}";

    public static string DatasourceHelpText(string? datasource) =>
        $"Current datasource: {datasource ?? "Automatic (Smart)"}";

    private async void BrowseInputFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickFolderAsync();
        if (path is not null)
            ViewModel.InputFolder = path;
    }

    private async void BrowseOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickFolderAsync();
        if (path is not null)
            ViewModel.OutputFolder = path;
    }

    private static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
