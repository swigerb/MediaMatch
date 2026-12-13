namespace MediaMatch.App.Services;

/// <summary>Selects a destination folder using the platform file picker.</summary>
public interface IFolderPickerService
{
    /// <summary>Returns the selected folder, or null when the picker is cancelled.</summary>
    Task<string?> PickFolderAsync(CancellationToken ct = default);
}
