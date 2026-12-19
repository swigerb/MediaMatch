namespace MediaMatch.Core.Configuration;

public static class PresetShortcutPolicy
{
    public const int MinimumNumber = 1;
    public const int MaximumNumber = 9;

    private static readonly string[] Values =
        Enumerable.Range(MinimumNumber, MaximumNumber)
            .Select(number => $"Ctrl+Shift+{number}")
            .ToArray();

    public static string[] GetOptions() => ["None", .. Values];

    public static string[] GetValues() => ["", .. Values];

    public static bool TryParseNumber(string? shortcut, out int number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(shortcut))
            return false;

        var compact = new string(
            shortcut.Where(character => !char.IsWhiteSpace(character)).ToArray());
        const string canonicalPrefix = "Ctrl+Shift+";
        const string legacyControlPrefix = "Ctrl+";
        const string legacyNumpadPrefix = "Ctrl+NumPad";

        string numberText;
        if (compact.StartsWith(canonicalPrefix, StringComparison.OrdinalIgnoreCase))
            numberText = compact[canonicalPrefix.Length..];
        else if (compact.StartsWith(legacyNumpadPrefix, StringComparison.OrdinalIgnoreCase))
            numberText = compact[legacyNumpadPrefix.Length..];
        else if (compact.StartsWith(legacyControlPrefix, StringComparison.OrdinalIgnoreCase))
            numberText = compact[legacyControlPrefix.Length..];
        else
            return false;

        return int.TryParse(numberText, out number) &&
            number is >= MinimumNumber and <= MaximumNumber;
    }

    public static string Canonicalize(string? shortcut) =>
        TryParseNumber(shortcut, out var number)
            ? Values[number - MinimumNumber]
            : string.Empty;

    public static bool IsReserved(string? shortcut) =>
        TryParseNumber(shortcut, out _) &&
        !Canonicalize(shortcut).Equals(
            shortcut?.Trim(),
            StringComparison.OrdinalIgnoreCase);

    public static bool IsDuplicate(
        string? shortcut,
        IEnumerable<string?> otherShortcuts)
    {
        var canonical = Canonicalize(shortcut);
        return !string.IsNullOrEmpty(canonical) &&
            otherShortcuts.Any(other =>
                canonical.Equals(
                    Canonicalize(other),
                    StringComparison.OrdinalIgnoreCase));
    }

    public static bool Migrate(
        IList<PresetDefinitionSettings>? presets)
    {
        if (presets is null)
            throw new SettingsPersistenceException(
                "Preset settings must contain an array.");

        var changed = false;
        var assigned = new HashSet<int>();

        foreach (var preset in presets)
        {
            if (preset is null || preset.Name is null)
                throw new SettingsPersistenceException(
                    "Preset settings contain an invalid preset.");
            if (preset.KeyboardShortcut is null)
            {
                preset.KeyboardShortcut = string.Empty;
                changed = true;
            }

            if (!TryParseNumber(preset.KeyboardShortcut, out var number) ||
                IsReserved(preset.KeyboardShortcut))
                continue;

            if (assigned.Add(number))
                continue;

            preset.KeyboardShortcut = string.Empty;
            changed = true;
        }

        foreach (var preset in presets)
        {
            var migrated = Canonicalize(preset.KeyboardShortcut);
            if (!IsReserved(preset.KeyboardShortcut))
                continue;

            if (!string.IsNullOrEmpty(migrated) &&
                TryParseNumber(migrated, out var number) &&
                assigned.Add(number))
            {
                if (!string.Equals(
                        preset.KeyboardShortcut,
                        migrated,
                        StringComparison.OrdinalIgnoreCase))
                {
                    preset.KeyboardShortcut = migrated;
                    changed = true;
                }
                continue;
            }

            if (!string.IsNullOrEmpty(preset.KeyboardShortcut))
            {
                preset.KeyboardShortcut = string.Empty;
                changed = true;
            }
        }

        foreach (var preset in presets.Where(preset =>
                     !IsReserved(preset.KeyboardShortcut) &&
                     string.IsNullOrEmpty(Canonicalize(preset.KeyboardShortcut))))
        {
            if (string.IsNullOrEmpty(preset.KeyboardShortcut))
                continue;

            preset.KeyboardShortcut = string.Empty;
            changed = true;
        }

        return changed;
    }
}
