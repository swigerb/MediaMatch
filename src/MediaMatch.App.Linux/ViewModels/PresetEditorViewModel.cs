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
    private readonly DatasourceMenuCatalog _datasourceCatalog;
    private readonly string[] _datasourceValues;

    public PresetEditorViewModel(IMediaProviderRegistry? providerRegistry = null)
    {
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
        SelectedShortcutIndex = Math.Max(0, Array.IndexOf(ShortcutValues, preset.KeyboardShortcut));
    }

    /// <summary>
    /// Builds a <see cref="PresetDefinitionSettings"/> from the current ViewModel state.
    /// </summary>
    public PresetDefinitionSettings ToPreset() => new()
    {
        Name = Name,
        InputFolder = InputFolder,
        IncludeFilter = IncludeFilter,
        ExcludeDirectories = ParseDelimitedList(ExcludeDirectories),
        RenamePattern = RenamePattern,
        OutputFolder = OutputFolder,
        KeyboardShortcut = ShortcutValues[SelectedShortcutIndex],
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
}
