using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for managing the list of presets (add / edit / delete).
/// Confirmed changes are persisted immediately and remain visible via <see cref="Presets"/>.
/// </summary>
/// <remarks>
/// WinUI only allows one ContentDialog open at a time. To launch the per-item editor
/// we must hide this dialog, run the editor, and then show this dialog again. The
/// managed session loop owns that sequencing so each show completes deterministically.
/// </remarks>
public sealed partial class PresetManagerDialog : ContentDialog
{
    private readonly List<PresetDefinitionSettings> _presets;
    private readonly IDialogService _dialogService;
    private readonly IExpressionEngine _expressionEngine;
    private readonly Func<IReadOnlyList<PresetDefinitionSettings>, CancellationToken, Task>? _persistPresets;
    private readonly IMediaProviderRegistry? _providerRegistry;
    private PresetManagerPendingAction? _pendingAction;
    private bool _transitionInProgress;

    /// <summary>The current preset list — updated in-place by add/edit/delete actions.</summary>
    public List<PresetDefinitionSettings> Presets => _presets;

    public PresetManagerDialog(List<PresetDefinitionSettings> presets)
        : this(
            presets,
            App.GetService<IDialogService>(),
            App.GetService<IExpressionEngine>(),
            providerRegistry: App.GetService<IMediaProviderRegistry>())
    {
    }

    public PresetManagerDialog(
        List<PresetDefinitionSettings> presets,
        IDialogService dialogService,
        IExpressionEngine expressionEngine,
        Func<IReadOnlyList<PresetDefinitionSettings>, CancellationToken, Task>? persistPresets = null,
        IMediaProviderRegistry? providerRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(expressionEngine);
        _presets = [.. presets];
        _dialogService = dialogService;
        _expressionEngine = expressionEngine;
        _persistPresets = persistPresets;
        _providerRegistry = providerRegistry;
        InitializeComponent();
        RefreshList();
    }

    /// <summary>
    /// Shows the manager dialog and returns only when the user has finished
    /// (Save or Cancel), even if the editor sub-dialog was opened in between.
    /// </summary>
    public Task<ContentDialogResult> ShowManagedAsync(
        CancellationToken cancellationToken = default) =>
        PresetManagerSession.RunAsync(
            _presets,
            () => _dialogService.ShowAsync(this),
            TakePendingAction,
            action => RunPendingEditorAsync(action, cancellationToken),
            preset => preset.Name,
            _persistPresets,
            RefreshList,
            cancellationToken,
            ConfirmDeleteAsync);

    private async Task<bool> ConfirmDeleteAsync(PresetDefinitionSettings preset) =>
        await _dialogService.ShowAsync(new ContentDialog
        {
            Title = UiText.Get("ConfigDeletePreset"),
            Content = UiText.Format("ConfigDeleteDetail", PresetDisplayName(preset.Name)),
            PrimaryButtonText = UiText.Get("ConfigDelete"),
            CloseButtonText = UiText.Get("ConfigCancel"),
            DefaultButton = ContentDialogButton.Close
        }) == ContentDialogResult.Primary;

    private void RefreshList()
    {
        PresetList.ItemsSource = null;
        PresetList.ItemsSource = _presets;
        EmptyMessage.Visibility = _presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_transitionInProgress) return;
        _transitionInProgress = true;
        _pendingAction = PresetManagerPendingAction.Add;
        Hide();
    }

    private void EditPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_transitionInProgress) return;
        if (sender is not FrameworkElement { DataContext: PresetDefinitionSettings preset }) return;

        var index = _presets.IndexOf(preset);
        if (index < 0) return;

        _transitionInProgress = true;
        _pendingAction = PresetManagerPendingAction.Edit(index);
        Hide();
    }

    private PresetManagerPendingAction? TakePendingAction()
    {
        var pendingAction = _pendingAction;
        _pendingAction = null;
        _transitionInProgress = false;
        return pendingAction;
    }

    private async Task<PresetEditorSessionResult<PresetDefinitionSettings>> RunPendingEditorAsync(
        PresetManagerPendingAction action,
        CancellationToken cancellationToken)
    {
        var existingPreset = action.PresetIndex is int index ? _presets[index] : null;
        var editor = new PresetEditorDialog(
            existingPreset,
            _presets.Select(candidate => candidate.Name),
            _dialogService,
            _expressionEngine,
            _providerRegistry,
            _presets.Select(candidate => candidate.KeyboardShortcut),
            existingPreset?.KeyboardShortcut);

        var result = await editor.ShowManagedAsync(cancellationToken);
        return new PresetEditorSessionResult<PresetDefinitionSettings>(
            result == ContentDialogResult.Primary,
            editor.Preset);
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if (_transitionInProgress) return;
        if (sender is not FrameworkElement { DataContext: PresetDefinitionSettings preset }) return;

        var index = _presets.IndexOf(preset);
        if (index < 0) return;

        _transitionInProgress = true;
        _pendingAction = PresetManagerPendingAction.Delete(index);
        Hide();
    }

    private void PresetList_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.Item is PresetDefinitionSettings preset)
            AutomationProperties.SetName(args.ItemContainer, PresetDisplayName(preset.Name));
    }

    public static string PresetDisplayName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? UiText.Get("ConfigUnnamed") : name.Trim();

    public static string EditPresetAutomationName(string? name) =>
        UiText.Format("ConfigEditNamed", PresetDisplayName(name));

    public static string DeletePresetAutomationName(string? name) =>
        UiText.Format("ConfigDeleteNamed", PresetDisplayName(name));

    public static string PresetSummary(
        string? inputFolder,
        string? outputFolder,
        string? datasource,
        string? keyboardShortcut,
        RenameAction renameAction,
        bool inPlace = false)
        => UiText.Format(
            "ConfigPresetSummary",
            string.IsNullOrWhiteSpace(inputFolder) ? UiText.Get("ConfigCurrentFolder") : inputFolder.Trim(),
            PresetEditorViewModel.DatasourceLabel(PresetSummaryFormatter.GetDatasourceLabel(datasource)),
            !string.IsNullOrWhiteSpace(outputFolder)
                ? outputFolder.Trim()
                : inPlace ? UiText.Get("ConfigInPlace") : UiText.Get("ConfigDefaultFolders"),
            renameAction switch
            {
                RenameAction.Move => UiText.Get("ConfigMove"),
                RenameAction.Copy => UiText.Get("ConfigCopy"),
                RenameAction.Reflink => UiText.Get("ConfigKeepLinkAction"),
                RenameAction.Symlink => UiText.Get("ConfigSymbolicLinkAction"),
                RenameAction.Hardlink => UiText.Get("ConfigHardLinkAction"),
                _ => PresetSummaryFormatter.GetActionLabel(renameAction)
            },
            string.IsNullOrWhiteSpace(keyboardShortcut) ? UiText.Get("ConfigNoShortcut") : keyboardShortcut.Trim());

    public static string EditPresetAutomationId(string? name) =>
        $"EditPreset{PresetAutomationId(name)}";

    public static string DeletePresetAutomationId(string? name) =>
        $"DeletePreset{PresetAutomationId(name)}";

    private static string PresetAutomationId(string? name) =>
        new((string.IsNullOrWhiteSpace(name) ? "Unnamed preset" : name)
            .Where(char.IsLetterOrDigit)
            .ToArray());
}
