using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Services;

public readonly record struct PresetManagerPendingAction(
    PresetManagerActionKind Kind,
    int? PresetIndex)
{
    public static PresetManagerPendingAction Add =>
        new(PresetManagerActionKind.Add, null);

    public static PresetManagerPendingAction Edit(int index) =>
        new(PresetManagerActionKind.Edit, index);

    public static PresetManagerPendingAction Delete(int index) =>
        new(PresetManagerActionKind.Delete, index);
}

public enum PresetManagerActionKind
{
    Add,
    Edit,
    Delete
}

public sealed record PresetEditorSessionResult<TPreset>(
    bool Accepted,
    TPreset? Preset) where TPreset : class;

public static class PresetManagerSession
{
    public static async Task<TManagerResult> RunAsync<TManagerResult, TPreset>(
        IList<TPreset> presets,
        Func<Task<TManagerResult>> showManager,
        Func<PresetManagerPendingAction?> takePendingAction,
        Func<PresetManagerPendingAction, Task<PresetEditorSessionResult<TPreset>>> runEditor,
        Func<TPreset, string?> getPresetName,
        Func<IReadOnlyList<TPreset>, CancellationToken, Task>? persistPresets = null,
        Action? presetsChanged = null,
        CancellationToken cancellationToken = default,
        Func<TPreset, Task<bool>>? confirmDelete = null)
        where TPreset : class
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var managerResult = await showManager();
            var pendingAction = takePendingAction();
            if (pendingAction is null)
                return managerResult;

            var action = pendingAction.Value;
            var proposed = presets.ToList();

            if (action.Kind == PresetManagerActionKind.Delete)
            {
                if (action.PresetIndex is not int deleteIndex ||
                    deleteIndex < 0 ||
                    deleteIndex >= proposed.Count)
                {
                    throw new InvalidOperationException(
                        $"Cannot delete preset at index {action.PresetIndex} because the list has changed.");
                }

                if (confirmDelete is null || !await confirmDelete(proposed[deleteIndex]))
                    continue;
                proposed.RemoveAt(deleteIndex);
            }
            else
            {
                var editorResult = await runEditor(action);
                cancellationToken.ThrowIfCancellationRequested();
                if (!editorResult.Accepted ||
                    editorResult.Preset is null ||
                    string.IsNullOrWhiteSpace(getPresetName(editorResult.Preset)))
                {
                    continue;
                }

                if (action.Kind == PresetManagerActionKind.Edit)
                {
                    if (action.PresetIndex is not int editIndex ||
                        editIndex < 0 ||
                        editIndex >= proposed.Count)
                    {
                        throw new InvalidOperationException(
                            $"Cannot edit preset at index {action.PresetIndex} because the list has changed.");
                    }

                    proposed[editIndex] = editorResult.Preset;
                }
                else
                {
                    proposed.Add(editorResult.Preset);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (persistPresets is not null)
                await persistPresets(proposed, cancellationToken);

            presets.Clear();
            foreach (var preset in proposed)
                presets.Add(preset);

            presetsChanged?.Invoke();
        }
    }

    public static Task SavePresetsAsync(
        ISettingsRepository settingsRepository,
        IReadOnlyList<PresetDefinitionSettings> presets,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(presets);

        var updatedPresets = presets.ToList();
        return settingsRepository.UpdateAsync(
            current =>
            {
                current.Presets = updatedPresets;
                current.PresetStarterSeedVersion =
                    PresetStarterCatalog.CurrentSeedVersion;
            },
            cancellationToken);
    }
}
