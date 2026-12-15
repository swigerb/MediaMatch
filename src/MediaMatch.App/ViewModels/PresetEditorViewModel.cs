using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the preset editor dialog — manages all preset properties
/// and converts between UI indices and domain model values.
/// </summary>
public partial class PresetEditorViewModel : ViewModelBase
{
    private readonly HashSet<string> _reservedNames;
    private readonly ExpressionEditorViewModel? _expressionPreview;

    /// <summary>Creates a preset editor with optional names reserved by other presets.</summary>
    public PresetEditorViewModel() : this(null, null, null)
    {
    }

    /// <summary>Creates a preset editor with live expression preview.</summary>
    public PresetEditorViewModel(IExpressionEngine expressionEngine)
        : this(null, null, expressionEngine)
    {
    }

    /// <summary>Creates a preset editor with optional names reserved by other presets.</summary>
    public PresetEditorViewModel(
        IEnumerable<string>? existingPresetNames = null,
        string? originalName = null)
        : this(existingPresetNames, originalName, null)
    {
    }

    /// <summary>Creates a preset editor with live expression preview.</summary>
    public PresetEditorViewModel(
        IEnumerable<string>? existingPresetNames,
        string? originalName,
        IExpressionEngine? expressionEngine)
    {
        _expressionPreview = expressionEngine is null
            ? null
            : new ExpressionEditorViewModel(expressionEngine);
        _reservedNames = new HashSet<string>(
            existingPresetNames?
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                ?? [],
            StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(originalName))
            _reservedNames.Remove(originalName.Trim());
    }

    /// <summary>Gets or sets the preset display name.</summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the preset input folder path.</summary>
    [ObservableProperty]
    public partial string InputFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the file include filter pattern.</summary>
    [ObservableProperty]
    public partial string IncludeFilter { get; set; } = string.Empty;

    /// <summary>Gets or sets comma- or semicolon-separated excluded directory names.</summary>
    [ObservableProperty]
    public partial string ExcludeDirectories { get; set; } = string.Empty;

    /// <summary>Gets or sets the rename pattern template.</summary>
    [ObservableProperty]
    public partial string RenamePattern { get; set; } = string.Empty;

    /// <summary>Gets or sets the output folder path for renamed files.</summary>
    [ObservableProperty]
    public partial string OutputFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected keyboard shortcut index.</summary>
    [ObservableProperty]
    public partial int SelectedShortcutIndex { get; set; }

    /// <summary>Gets or sets the selected data source index.</summary>
    [ObservableProperty]
    public partial int SelectedDatasourceIndex { get; set; }

    /// <summary>Gets or sets the selected language index.</summary>
    [ObservableProperty]
    public partial int SelectedLanguageIndex { get; set; }

    /// <summary>Gets or sets the selected episode ordering index.</summary>
    [ObservableProperty]
    public partial int SelectedEpisodeOrderIndex { get; set; }

    /// <summary>Gets or sets the selected match mode index.</summary>
    [ObservableProperty]
    public partial int SelectedMatchModeIndex { get; set; }

    /// <summary>Gets or sets the selected rename action index.</summary>
    [ObservableProperty]
    public partial int SelectedRenameActionIndex { get; set; }

    /// <summary>Gets the warning shown when a removed datasource is recovered.</summary>
    [ObservableProperty]
    public partial string DatasourceRecoveryMessage { get; set; } = string.Empty;

    /// <summary>Gets whether the loaded preset needs datasource recovery.</summary>
    public bool HasDatasourceRecovery => !string.IsNullOrEmpty(DatasourceRecoveryMessage);

    /// <summary>Gets whether the preset can be saved.</summary>
    public bool CanSave =>
        string.IsNullOrEmpty(NameValidationMessage) &&
        IsRenamePatternValid;

    /// <summary>Gets whether the name field currently has a validation error.</summary>
    public bool HasNameValidationError => !CanSave;

    /// <summary>Gets the validation error for the preset name.</summary>
    public string NameValidationMessage
    {
        get
        {
            var name = Name.Trim();
            if (name.Length == 0)
                return "Enter a preset name.";

            return _reservedNames.Contains(name)
                ? $"A preset named '{name}' already exists."
                : string.Empty;
        }
    }

    /// <summary>Gets whether the optional rename pattern is valid.</summary>
    public bool IsRenamePatternValid =>
        _expressionPreview is null ||
        string.IsNullOrWhiteSpace(RenamePattern) ||
        _expressionPreview.IsValid;

    /// <summary>Gets the live rename expression preview.</summary>
    public string RenamePatternPreview =>
        string.IsNullOrWhiteSpace(RenamePattern)
            ? "The default rename pattern will be used."
            : _expressionPreview?.Preview ?? string.Empty;

    /// <summary>Gets the validation result for the rename expression.</summary>
    public string RenamePatternValidationMessage =>
        string.IsNullOrWhiteSpace(RenamePattern)
            ? "The expression is optional for this preset."
            : _expressionPreview?.ValidationMessage ?? string.Empty;

    /// <summary>Gets the available data source labels.</summary>
    public string[] DatasourceOptions { get; } =
    [
        "Automatic", "AniList", "Jikan", "TVmaze", "TheTVDB", "TheMovieDB (TV)",
        "TheMovieDB (Movies)", "Wikidata"
    ];

    /// <summary>Gets the available language labels with flag emoji.</summary>
    public string[] LanguageOptions { get; } =
    [
        "English (en)",
        "German (de)",
        "French (fr)",
        "Spanish (es)",
        "Brazilian Portuguese (pt-BR)",
        "Russian (ru)",
        "Chinese (zh)",
        "Taiwanese Chinese (zh-TW)",
        "Japanese (ja)",
        "Romanized Japanese (ja-Latn)",
        "Afrikaans (af)",
        "Albanian (sq)",
        "Arabic (ar)",
        "Armenian (hy)",
        "Bulgarian (bg)",
        "Catalan (ca)",
        "Croatian (hr)",
        "Czech (cs)",
        "Danish (da)",
        "Dutch (nl)",
        "Finnish (fi)",
        "Canadian French (fr-CA)",
        "Greek (el)",
        "Hebrew (he)",
        "Hindi (hi)",
        "Hungarian (hu)",
        "Icelandic (is)",
        "Indonesian (id)",
        "Italian (it)",
        "Korean (ko)",
        "Latvian (lv)",
        "Lithuanian (lt)",
        "Macedonian (mk)",
        "Malay (ms)",
        "Cantonese (yue)",
        "Norwegian (no)",
        "Persian (fa)",
        "Polish (pl)",
        "Portuguese (pt)",
        "Romanian (ro)",
        "Serbian (sr)",
        "Slovak (sk)",
        "Slovenian (sl)",
        "Mexican Spanish (es-MX)",
        "Swedish (sv)",
        "Thai (th)",
        "Turkish (tr)",
        "Ukrainian (uk)",
        "Vietnamese (vi)"
    ];

    /// <summary>Gets the available episode ordering labels.</summary>
    public string[] EpisodeOrderOptions { get; } = ["Airdate", "DVD", "Absolute", "Date and Title"];

    /// <summary>Gets the available match mode labels.</summary>
    public string[] MatchModeOptions { get; } = ["Opportunistic", "Strict"];

    /// <summary>Gets the available rename action labels.</summary>
    public string[] RenameActionOptions { get; } = ["Rename", "Copy", "Keeplink", "Symlink", "Hardlink"];

    /// <summary>Gets the available keyboard shortcut labels.</summary>
    public string[] KeyboardShortcutOptions { get; } =
    [
        "None",
        "Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5", "Ctrl+6", "Ctrl+7", "Ctrl+8", "Ctrl+9",
        "Ctrl+NumPad 1", "Ctrl+NumPad 2", "Ctrl+NumPad 3", "Ctrl+NumPad 4", "Ctrl+NumPad 5",
        "Ctrl+NumPad 6", "Ctrl+NumPad 7", "Ctrl+NumPad 8", "Ctrl+NumPad 9"
    ];

    private static readonly string[] ShortcutValues =
    [
        "",
        "Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5", "Ctrl+6", "Ctrl+7", "Ctrl+8", "Ctrl+9",
        "Ctrl+NumPad1", "Ctrl+NumPad2", "Ctrl+NumPad3", "Ctrl+NumPad4", "Ctrl+NumPad5",
        "Ctrl+NumPad6", "Ctrl+NumPad7", "Ctrl+NumPad8", "Ctrl+NumPad9"
    ];

    private static readonly string[] DatasourceValues =
    [
        "auto", "anilist", "jikan", "tvmaze", "tvdb", "tmdb_tv", "tmdb", "wikidata"
    ];
    private static readonly string[] LanguageCodes =
    [
        "en", "de", "fr", "es", "pt-BR", "ru", "zh", "zh-TW", "ja", "ja-Latn",
        "af", "sq", "ar", "hy", "bg", "ca", "hr", "cs", "da", "nl",
        "fi", "fr-CA", "el", "he", "hi", "hu", "is", "id", "it", "ko",
        "lv", "lt", "mk", "ms", "yue", "no", "fa", "pl", "pt", "ro",
        "sr", "sk", "sl", "es-MX", "sv", "th", "tr", "uk", "vi"
    ];
    private static readonly string[] EpisodeOrderValues = ["airdate", "dvd", "absolute", "date_title"];
    private static readonly string[] MatchModeValues = ["opportunistic", "strict"];
    private static readonly RenameAction[] RenameActionValues = [RenameAction.Move, RenameAction.Copy, RenameAction.Reflink, RenameAction.Symlink, RenameAction.Hardlink];

    /// <summary>
    /// Populates all ViewModel properties from an existing preset definition.
    /// </summary>
    public void LoadFromPreset(PresetDefinitionSettings preset)
    {
        Name = preset.Name;
        InputFolder = preset.InputFolder;
        IncludeFilter = preset.IncludeFilter;
        ExcludeDirectories = string.Join(", ", preset.ExcludeDirectories);
        RenamePattern = preset.RenamePattern;
        OutputFolder = preset.OutputFolder;

        SelectedDatasourceIndex = Array.FindIndex(
            DatasourceValues,
            datasource => string.Equals(
                datasource,
                preset.Datasource,
                StringComparison.OrdinalIgnoreCase));
        if (SelectedDatasourceIndex < 0)
        {
            SelectedDatasourceIndex = 0;
            DatasourceRecoveryMessage =
                $"The preset datasource '{preset.Datasource}' is no longer available. Automatic will be saved instead.";
        }
        else
        {
            DatasourceRecoveryMessage = string.Empty;
        }
        SelectedLanguageIndex = Math.Max(0, Array.IndexOf(LanguageCodes, preset.Language));
        SelectedEpisodeOrderIndex = Math.Max(0, Array.IndexOf(EpisodeOrderValues, preset.EpisodeOrder));
        SelectedMatchModeIndex = Math.Max(0, Array.IndexOf(MatchModeValues, preset.MatchMode));
        SelectedRenameActionIndex = Math.Max(0, Array.IndexOf(RenameActionValues, preset.RenameActionType));
        SelectedShortcutIndex = Math.Max(0, Array.IndexOf(ShortcutValues, preset.KeyboardShortcut));
    }

    /// <summary>
    /// Builds a <see cref="PresetDefinitionSettings"/> from the current ViewModel state.
    /// </summary>
    public PresetDefinitionSettings ToPreset() => new()
    {
        Name = Name.Trim(),
        InputFolder = InputFolder,
        IncludeFilter = IncludeFilter,
        ExcludeDirectories = ParseDelimitedList(ExcludeDirectories),
        RenamePattern = RenamePattern,
        OutputFolder = OutputFolder,
        KeyboardShortcut = ShortcutValues[SelectedShortcutIndex],
        Datasource = DatasourceValues[SelectedDatasourceIndex],
        Language = LanguageCodes[SelectedLanguageIndex],
        EpisodeOrder = EpisodeOrderValues[SelectedEpisodeOrderIndex],
        MatchMode = MatchModeValues[SelectedMatchModeIndex],
        RenameActionType = RenameActionValues[SelectedRenameActionIndex],
    };

    private static List<string> ParseDelimitedList(string value) =>
        string.IsNullOrEmpty(value)
            ? []
            : value.Split(
                [',', ';', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(HasNameValidationError));
        OnPropertyChanged(nameof(NameValidationMessage));
    }

    partial void OnRenamePatternChanged(string value)
    {
        if (_expressionPreview is not null)
            _expressionPreview.Expression = value;

        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(IsRenamePatternValid));
        OnPropertyChanged(nameof(RenamePatternPreview));
        OnPropertyChanged(nameof(RenamePatternValidationMessage));
    }
}
