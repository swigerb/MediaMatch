using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Application.Metadata;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;

namespace MediaMatch.App.Linux.ViewModels;

/// <summary>
/// ViewModel for the preset editor dialog — manages all preset properties
/// and converts between UI indices and domain model values.
/// </summary>
public partial class PresetEditorViewModel : ViewModelBase
{
    private readonly HashSet<string> _reservedNames;
    private readonly HashSet<string> _reservedShortcuts;
    private readonly DatasourceMenuCatalog _datasourceCatalog;
    private readonly string[] _datasourceValues;
    private bool _inPlace;

    public PresetEditorViewModel(
        IMediaProviderRegistry? providerRegistry = null,
        IEnumerable<string>? existingPresetNames = null,
        string? originalName = null,
        IEnumerable<string?>? existingPresetShortcuts = null,
        string? originalShortcut = null)
    {
        _reservedNames = new HashSet<string>(
            existingPresetNames?
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                ?? [],
            StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(originalName))
            _reservedNames.Remove(originalName.Trim());
        var reservedShortcuts = existingPresetShortcuts?
            .Select(PresetShortcutPolicy.Canonicalize)
            .Where(shortcut => !string.IsNullOrEmpty(shortcut))
            .ToList() ?? [];
        var canonicalOriginalShortcut =
            PresetShortcutPolicy.Canonicalize(originalShortcut);
        var originalShortcutIndex = reservedShortcuts.FindIndex(shortcut =>
            shortcut.Equals(
                canonicalOriginalShortcut,
                StringComparison.OrdinalIgnoreCase));
        if (originalShortcutIndex >= 0)
            reservedShortcuts.RemoveAt(originalShortcutIndex);
        _reservedShortcuts = new HashSet<string>(
            reservedShortcuts,
            StringComparer.OrdinalIgnoreCase);
        _datasourceCatalog = new DatasourceMenuCatalog(providerRegistry);
        var options = new[] { _datasourceCatalog.Automatic }
            .Concat(_datasourceCatalog.PresetItems)
            .ToArray();
        DatasourceOptions = options.Select(option => option.Text).ToArray();
        _datasourceValues = options.Select(option => option.SelectionValue).ToArray();
    }

    /// <summary>Gets or sets the preset display name.</summary>
    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>Gets or sets the preset input folder path.</summary>
    [ObservableProperty]
    private string _inputFolder = string.Empty;

    /// <summary>Gets or sets the file include filter pattern.</summary>
    [ObservableProperty]
    private string _includeFilter = string.Empty;

    /// <summary>Gets or sets comma- or semicolon-separated excluded directory names.</summary>
    [ObservableProperty]
    private string _excludeDirectories = string.Empty;

    /// <summary>Gets or sets the rename pattern template.</summary>
    [ObservableProperty]
    private string _renamePattern = string.Empty;

    /// <summary>Gets or sets the output folder path for renamed files.</summary>
    [ObservableProperty]
    private string _outputFolder = string.Empty;

    /// <summary>Gets or sets the selected keyboard shortcut index.</summary>
    [ObservableProperty]
    private int _selectedShortcutIndex;
    /// <summary>Gets or sets the selected data source index.</summary>
    [ObservableProperty]
    private int _selectedDatasourceIndex;
    /// <summary>Gets or sets the selected language index.</summary>
    [ObservableProperty]
    private int _selectedLanguageIndex;
    /// <summary>Gets or sets the selected episode ordering index.</summary>
    [ObservableProperty]
    private int _selectedEpisodeOrderIndex;
    /// <summary>Gets or sets the selected match mode index.</summary>
    [ObservableProperty]
    private int _selectedMatchModeIndex;
    /// <summary>Gets or sets the selected rename action index.</summary>
    [ObservableProperty]
    private int _selectedRenameActionIndex;

    /// <summary>Gets the warning shown when a removed datasource is recovered.</summary>
    [ObservableProperty]
    private string _datasourceRecoveryMessage = string.Empty;

    /// <summary>Gets whether the loaded preset needs datasource recovery.</summary>
    public bool HasDatasourceRecovery => !string.IsNullOrEmpty(DatasourceRecoveryMessage);

    public bool CanSave =>
        string.IsNullOrEmpty(NameValidationMessage) &&
        string.IsNullOrEmpty(KeyboardShortcutValidationMessage);

    public bool HasNameValidationError =>
        !string.IsNullOrEmpty(NameValidationMessage);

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

    public bool HasKeyboardShortcutValidationError =>
        !string.IsNullOrEmpty(KeyboardShortcutValidationMessage);

    public string KeyboardShortcutValidationMessage
    {
        get
        {
            var shortcut = SelectedShortcutValue;
            if (string.IsNullOrEmpty(shortcut))
                return string.Empty;
            return _reservedShortcuts.Contains(shortcut)
                ? $"The shortcut {shortcut} is already assigned to another preset."
                : string.Empty;
        }
    }

    /// <summary>Gets the available data source labels.</summary>
    public string[] DatasourceOptions { get; }

    /// <summary>Gets the available language labels with flag emoji.</summary>
    public string[] LanguageOptions { get; } =
    [
        "🇬🇧 English",
        "🇩🇪 German",
        "🇫🇷 French",
        "🇪🇸 Spanish",
        "🇧🇷 Brazilian Portuguese",
        "🇷🇺 Russian",
        "🇨🇳 Chinese",
        "🇹🇼 Taiwanese Chinese",
        "🇯🇵 Japanese",
        "🇯🇵 Romanized Japanese",
        "🇿🇦 Afrikaans",
        "🇦🇱 Albanian",
        "🇸🇦 Arabic",
        "🇦🇲 Armenian",
        "🇧🇬 Bulgarian",
        "🇪🇸 Catalan",
        "🇭🇷 Croatian",
        "🇨🇿 Czech",
        "🇩🇰 Danish",
        "🇳🇱 Dutch",
        "🇫🇮 Finnish",
        "🇨🇦 Canadian French",
        "🇬🇷 Greek",
        "🇮🇱 Hebrew",
        "🇮🇳 Hindi",
        "🇭🇺 Hungarian",
        "🇮🇸 Icelandic",
        "🇮🇩 Indonesian",
        "🇮🇹 Italian",
        "🇰🇷 Korean",
        "🇱🇻 Latvian",
        "🇱🇹 Lithuanian",
        "🇲🇰 Macedonian",
        "🇲🇾 Malay",
        "🇭🇰 Cantonese",
        "🇳🇴 Norwegian",
        "🇮🇷 Persian",
        "🇵🇱 Polish",
        "🇵🇹 Portuguese",
        "🇷🇴 Romanian",
        "🇷🇸 Serbian",
        "🇸🇰 Slovak",
        "🇸🇮 Slovenian",
        "🇲🇽 Mexican Spanish",
        "🇸🇪 Swedish",
        "🇹🇭 Thai",
        "🇹🇷 Turkish",
        "🇺🇦 Ukrainian",
        "🇻🇳 Vietnamese"
    ];

    /// <summary>Gets the available episode ordering labels.</summary>
    public string[] EpisodeOrderOptions { get; } = ["Airdate", "DVD", "Absolute", "Date and Title"];

    /// <summary>Gets the available match mode labels.</summary>
    public string[] MatchModeOptions { get; } = ["Opportunistic", "Strict"];

    /// <summary>Gets the available rename action labels.</summary>
    public string[] RenameActionOptions { get; } = ["Rename", "Copy", "Keeplink", "Symlink", "Hardlink"];

    /// <summary>Gets the available keyboard shortcut labels.</summary>
    public string[] KeyboardShortcutOptions { get; } =
        PresetShortcutPolicy.GetOptions();

    private static readonly string[] ShortcutValues =
        PresetShortcutPolicy.GetValues();

    private string SelectedShortcutValue =>
        SelectedShortcutIndex >= 0 && SelectedShortcutIndex < ShortcutValues.Length
            ? ShortcutValues[SelectedShortcutIndex]
            : string.Empty;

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
        _inPlace = preset.InPlace;

        SelectedDatasourceIndex = Array.FindIndex(
            _datasourceValues,
            datasource => string.Equals(
                datasource,
                _datasourceCatalog.Get(preset.Datasource).SelectionValue,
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
        SelectedShortcutIndex = Math.Max(
            0,
            Array.IndexOf(
                ShortcutValues,
                PresetShortcutPolicy.Canonicalize(preset.KeyboardShortcut)));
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
        InPlace = _inPlace && string.IsNullOrWhiteSpace(OutputFolder),
        KeyboardShortcut = SelectedShortcutValue,
        Datasource = _datasourceValues[SelectedDatasourceIndex],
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

    partial void OnSelectedShortcutIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(HasKeyboardShortcutValidationError));
        OnPropertyChanged(nameof(KeyboardShortcutValidationMessage));
    }
}
