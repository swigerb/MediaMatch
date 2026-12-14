using MediaMatch.Core.Configuration;
using MediaMatch.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for managing the list of presets (add / edit / delete).
/// Returns the updated list via <see cref="Presets"/> when the user clicks Save.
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
    private PresetManagerPendingAction? _pendingAction;

    /// <summary>The current preset list — updated in-place by add/edit/delete actions.</summary>
    public List<PresetDefinitionSettings> Presets => _presets;

    public PresetManagerDialog(List<PresetDefinitionSettings> presets)
        : this(presets, App.GetService<IDialogService>())
    {
    }

    public PresetManagerDialog(
        List<PresetDefinitionSettings> presets,
        IDialogService dialogService)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        _presets = [.. presets];
        _dialogService = dialogService;
        InitializeComponent();
        RefreshList();
    }

    /// <summary>
    /// Shows the manager dialog and returns only when the user has finished
    /// (Save or Cancel), even if the editor sub-dialog was opened in between.
    /// </summary>
    public Task<ContentDialogResult> ShowManagedAsync() =>
        PresetManagerSession.RunAsync(
            _presets,
            () => _dialogService.ShowAsync(this),
            TakePendingAction,
            RunPendingEditorAsync,
            preset => preset.Name,
            RefreshList);

    private void RefreshList()
    {
        PresetList.ItemsSource = null;
        PresetList.ItemsSource = _presets;
        EmptyMessage.Visibility = _presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddPreset_Click(object sender, RoutedEventArgs e)
    {
        _pendingAction = PresetManagerPendingAction.Add;
        Hide();
    }

    private void EditPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PresetDefinitionSettings preset }) return;

        var index = _presets.IndexOf(preset);
        if (index < 0) return;

        _pendingAction = PresetManagerPendingAction.Edit(index);
        Hide();
    }

    private PresetManagerPendingAction? TakePendingAction()
    {
        var pendingAction = _pendingAction;
        _pendingAction = null;
        return pendingAction;
    }

    private async Task<PresetEditorSessionResult<PresetDefinitionSettings>> RunPendingEditorAsync(
        PresetManagerPendingAction action)
    {
        var existingPreset = action.EditIndex is int index ? _presets[index] : null;
        var editor = new PresetEditorDialog(
            existingPreset,
            _presets.Select(candidate => candidate.Name));

        var result = await _dialogService.ShowAsync(editor);
        return new PresetEditorSessionResult<PresetDefinitionSettings>(
            result == ContentDialogResult.Primary,
            editor.Preset);
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PresetDefinitionSettings preset }) return;
        _presets.Remove(preset);
        RefreshList();
    }

    private void PresetList_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.Item is PresetDefinitionSettings preset)
            AutomationProperties.SetName(args.ItemContainer, PresetDisplayName(preset.Name));
    }

    public static string PresetDisplayName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Unnamed preset" : name.Trim();

    public static string EditPresetAutomationName(string? name) =>
        $"Edit preset {PresetDisplayName(name)}";

    public static string DeletePresetAutomationName(string? name) =>
        $"Delete preset {PresetDisplayName(name)}";
}
