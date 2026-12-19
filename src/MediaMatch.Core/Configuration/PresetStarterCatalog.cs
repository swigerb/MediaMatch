using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Configuration;

public static class PresetStarterCatalog
{
    public const int CurrentSeedVersion = 1;

    public static IReadOnlyList<PresetDefinitionSettings> Create() =>
    [
        new()
        {
            Name = "Plex TV Shows",
            RenamePattern = RenameSettings.DefaultSeriesPattern,
            Datasource = "auto",
            MatchMode = "opportunistic",
            RenameActionType = RenameAction.Move,
            IncludeFilter = "*.mkv, *.mp4, *.avi",
            ExcludeDirectories = ["Samples", "Extras"],
            KeyboardShortcut = "Ctrl+Shift+1"
        },
        new()
        {
            Name = "Plex Movies",
            RenamePattern = RenameSettings.DefaultMoviePattern,
            Datasource = "auto",
            MatchMode = "opportunistic",
            RenameActionType = RenameAction.Move,
            IncludeFilter = "*.mkv, *.mp4, *.avi",
            ExcludeDirectories = ["Samples", "Extras"],
            KeyboardShortcut = "Ctrl+Shift+2"
        },
        new()
        {
            Name = "Jellyfin TV Shows",
            RenamePattern = "{n}/Season {s00}/{jellyfin}{ext}",
            Datasource = "auto",
            MatchMode = "opportunistic",
            RenameActionType = RenameAction.Move,
            IncludeFilter = "*.mkv, *.mp4, *.avi",
            ExcludeDirectories = ["Samples", "Extras"],
            KeyboardShortcut = "Ctrl+Shift+3"
        },
        new()
        {
            Name = "Simple In-Place",
            RenamePattern = string.Empty,
            InPlace = true,
            Datasource = "auto",
            MatchMode = "opportunistic",
            RenameActionType = RenameAction.Move,
            IncludeFilter = "*.mkv, *.mp4, *.avi",
            ExcludeDirectories = ["Samples", "Extras"],
            KeyboardShortcut = "Ctrl+Shift+4"
        }
    ];
}

public static class PresetSettingsMigration
{
    public static bool Apply(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var changed = PresetShortcutPolicy.Migrate(settings.Presets);
        var legacyInPlace = settings.Presets.FirstOrDefault(
            preset =>
                string.Equals(
                    preset.Name,
                    "Simple In-Place",
                    StringComparison.Ordinal) &&
                string.IsNullOrWhiteSpace(preset.RenamePattern) &&
                string.IsNullOrWhiteSpace(preset.OutputFolder));
        if (legacyInPlace is { InPlace: false })
        {
            legacyInPlace.InPlace = true;
            changed = true;
        }

        if (settings.PresetStarterSeedVersion >= PresetStarterCatalog.CurrentSeedVersion)
            return changed;

        var existingNames = settings.Presets
            .Select(preset => preset.Name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assignedShortcuts = settings.Presets
            .Select(preset => preset.KeyboardShortcut)
            .Where(shortcut => !string.IsNullOrWhiteSpace(shortcut))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var starter in PresetStarterCatalog.Create())
        {
            if (!existingNames.Add(starter.Name))
                continue;

            if (!assignedShortcuts.Add(starter.KeyboardShortcut))
                starter.KeyboardShortcut = string.Empty;

            settings.Presets.Add(starter);
        }

        settings.PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion;
        return true;
    }
}
