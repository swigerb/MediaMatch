namespace MediaMatch.App.Services;

public readonly record struct PresetManagerPendingAction(int? EditIndex)
{
    public static PresetManagerPendingAction Add => new(null);

    public static PresetManagerPendingAction Edit(int index) => new(index);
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
        Action? presetsChanged = null)
        where TPreset : class
    {
        while (true)
        {
            var managerResult = await showManager();
            var pendingAction = takePendingAction();
            if (pendingAction is null)
                return managerResult;

            var editorResult = await runEditor(pendingAction.Value);
            if (!editorResult.Accepted ||
                editorResult.Preset is null ||
                string.IsNullOrWhiteSpace(getPresetName(editorResult.Preset)))
            {
                continue;
            }

            if (pendingAction.Value.EditIndex is int editIndex)
            {
                if (editIndex < 0 || editIndex >= presets.Count)
                    throw new InvalidOperationException(
                        $"Cannot edit preset at index {editIndex} because the list has changed.");

                presets[editIndex] = editorResult.Preset;
            }
            else
            {
                presets.Add(editorResult.Preset);
            }

            presetsChanged?.Invoke();
        }
    }
}
