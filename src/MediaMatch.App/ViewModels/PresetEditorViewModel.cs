using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Application.Metadata;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Services;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the preset editor dialog — manages all preset properties
/// and converts between UI indices and domain model values.
/// </summary>
public partial class PresetEditorViewModel : ViewModelBase
{
    private readonly HashSet<string> _reservedNames;
    private readonly HashSet<string> _reservedShortcuts;
    private readonly ExpressionEditorViewModel? _expressionPreview;
    private readonly DatasourceMenuCatalog _datasourceCatalog;
    private readonly string[] _datasourceValues;
    private bool _inPlace;

    /// <summary>Creates a preset editor with optional names reserved by other presets.</summary>
    public PresetEditorViewModel() : this(null, null, null, null)
    {
    }

    /// <summary>Creates a preset editor with live expression preview.</summary>
    public PresetEditorViewModel(IExpressionEngine expressionEngine)
        : this(null, null, expressionEngine, null)
    {
    }

    /// <summary>Creates a preset editor with live expression preview and registry-backed datasources.</summary>
    public PresetEditorViewModel(
        IExpressionEngine expressionEngine,
        IMediaProviderRegistry providerRegistry)
        : this(null, null, expressionEngine, providerRegistry)
    {
    }

    /// <summary>Creates a preset editor with optional names reserved by other presets.</summary>
    public PresetEditorViewModel(
        IEnumerable<string>? existingPresetNames = null,
        string? originalName = null)
        : this(existingPresetNames, originalName, null, null)
    {
    }

    /// <summary>Creates a preset editor with live expression preview.</summary>
    public PresetEditorViewModel(
        IEnumerable<string>? existingPresetNames,
        string? originalName,
        IExpressionEngine? expressionEngine,
        IMediaProviderRegistry? providerRegistry = null,
        IEnumerable<string?>? existingPresetShortcuts = null,
        string? originalShortcut = null)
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
        DatasourceOptions = options.Select(DatasourceText).ToArray();
        _datasourceValues = options
            .Select(option => option.SelectionValue)
            .ToArray();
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
        string.IsNullOrEmpty(KeyboardShortcutValidationMessage) &&
        IsRenamePatternValid;

    /// <summary>Gets whether the name field currently has a validation error.</summary>
    public bool HasNameValidationError =>
        !string.IsNullOrEmpty(NameValidationMessage);

    /// <summary>Gets the validation error for the preset name.</summary>
    public string NameValidationMessage
    {
        get
        {
            var name = Name.Trim();
            if (name.Length == 0)
                return UiText.Get("ConfigPresetName");

            return _reservedNames.Contains(name)
                ? UiText.Format("ConfigPresetExists", name)
                : string.Empty;
        }
    }

    /// <summary>Gets whether the optional rename pattern is valid.</summary>
    public bool IsRenamePatternValid =>
        _expressionPreview is null ||
        string.IsNullOrWhiteSpace(RenamePattern) ||
        _expressionPreview.IsValid;

    public bool HasRenamePatternValidationError =>
        !string.IsNullOrWhiteSpace(RenamePattern) &&
        !IsRenamePatternValid;

    /// <summary>Gets whether the selected shortcut is unavailable or reserved.</summary>
    public bool HasKeyboardShortcutValidationError =>
        !string.IsNullOrEmpty(KeyboardShortcutValidationMessage);

    /// <summary>Gets the live shortcut collision validation message.</summary>
    public string KeyboardShortcutValidationMessage
    {
        get
        {
            var shortcut = SelectedShortcutValue;
            if (string.IsNullOrEmpty(shortcut))
                return string.Empty;
            if (_reservedShortcuts.Contains(shortcut))
                return UiText.Format("ConfigShortcutAssigned", shortcut);
            if (PresetShortcutPolicy.IsReserved(shortcut))
                return UiText.Format("ConfigShortcutReserved", shortcut);
            return string.Empty;
        }
    }

    /// <summary>Gets the live rename expression preview.</summary>
    public string RenamePatternPreview =>
        string.IsNullOrWhiteSpace(RenamePattern)
            ? UiText.Get("ConfigDefaultRename")
            : _expressionPreview?.Preview ?? string.Empty;

    /// <summary>Gets the validation result for the rename expression.</summary>
    public string RenamePatternValidationMessage =>
        string.IsNullOrWhiteSpace(RenamePattern)
            ? UiText.Get("ConfigExpressionOptional")
            : _expressionPreview?.ValidationMessage ?? string.Empty;

    /// <summary>Gets the available data source labels.</summary>
    public string[] DatasourceOptions { get; }

    public IReadOnlyList<DatasourceMenuItem> DatasourcePresetItems =>
        _datasourceCatalog.PresetItems;

    /// <summary>Gets the label for the selected datasource.</summary>
    public string SelectedDatasourceText =>
        SelectedDatasourceIndex >= 0 &&
        SelectedDatasourceIndex < DatasourceOptions.Length
            ? DatasourceOptions[SelectedDatasourceIndex]
            : UiText.Get("ConfigSmart");

    internal static string DatasourceText(DatasourceMenuItem item)
    {
        if (item.SelectionValue == "auto")
            return UiText.Get("ConfigSmart");

        // The registry and the no-registry fallback both include an auth suffix.
        var label = item.Label;
        var index = label.LastIndexOf(" (", StringComparison.Ordinal);
        if (index >= 0)
        {
            var provider = DatasourceLabel(label[..index]);
            label = label[index..] switch
            {
                " (Free)" => UiText.Format("ConfigFreeSource", provider),
                " (API Key)" => UiText.Format("ConfigApiSource", provider),
                " (PIN/Key)" => UiText.Format("ConfigPinSource", provider),
                " (Offline)" => UiText.Format("ConfigOfflineSource", provider),
                _ => label
            };
        }

        return item.IsConfigured
            ? label
            : item.AuthMode == Core.Providers.ProviderAuthMode.LocalIndex
                ? UiText.Format("ConfigDownloadSource", label)
                : UiText.Format("ConfigSetupSource", label);
    }

    internal static string DatasourceLabel(string label)
    {
        if (label.EndsWith(" - Movies", StringComparison.Ordinal))
            return UiText.Format("ConfigMoviesSource", DatasourceLabel(label[..^" - Movies".Length]));
        if (label.EndsWith(" - TV", StringComparison.Ordinal))
            return UiText.Format("ConfigTvSource", label[..^" - TV".Length]);
        return label switch
        {
            "Local IMDb" => UiText.Get("ConfigLocalImdb"),
            "Local IMDb Index" => UiText.Get("ConfigLocalIndex"),
            "Automatic" => UiText.Get("ConfigAutomatic"),
            _ => label
        };
    }

    public bool IsAutomaticDatasource => IsSelectedDatasource("auto");
    public bool IsTvMazeDatasource => IsSelectedDatasource("tvmaze");
    public bool IsTmdbTvDatasource => IsSelectedDatasource("tmdb_tv");
    public bool IsTvDbDatasource => IsSelectedDatasource("tvdb");
    public bool IsOmdbTvDatasource => IsSelectedDatasource("omdb_tv");
    public bool IsImdbLocalDatasource => IsSelectedDatasource("imdb-local");
    public bool IsWikidataDatasource => IsSelectedDatasource("wikidata");
    public bool IsTmdbMovieDatasource => IsSelectedDatasource("tmdb");
    public bool IsOmdbMovieDatasource => IsSelectedDatasource("omdb");
    public bool IsAniListDatasource => IsSelectedDatasource("anilist");
    public bool IsJikanDatasource => IsSelectedDatasource("jikan");

    public DatasourceMenuItem AutomaticDatasource => _datasourceCatalog.Automatic;
    public DatasourceMenuItem TvMazeDatasource => _datasourceCatalog.Get("tvmaze");
    public DatasourceMenuItem TmdbTvDatasource => _datasourceCatalog.Get("tmdb_tv");
    public DatasourceMenuItem TvDbDatasource => _datasourceCatalog.Get("tvdb");
    public DatasourceMenuItem OmdbTvDatasource => _datasourceCatalog.Get("omdb_tv");
    public DatasourceMenuItem ImdbLocalDatasource => _datasourceCatalog.Get("imdb-local");
    public DatasourceMenuItem WikidataDatasource => _datasourceCatalog.Get("wikidata");
    public DatasourceMenuItem TmdbMovieDatasource => _datasourceCatalog.Get("tmdb");
    public DatasourceMenuItem OmdbMovieDatasource => _datasourceCatalog.Get("omdb");
    public DatasourceMenuItem AniListDatasource => _datasourceCatalog.Get("anilist");
    public DatasourceMenuItem JikanDatasource => _datasourceCatalog.Get("jikan");

    [RelayCommand]
    private void SelectDatasource(string? datasource)
    {
        var selection = _datasourceCatalog.Get(datasource ?? "auto");
        var index = Array.FindIndex(
            _datasourceValues,
            value => value.Equals(
                selection.SelectionValue,
                StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            SelectedDatasourceIndex = index;
    }

    /// <summary>Canonical datasource IDs exposed by the preset catalog.</summary>
    public IReadOnlyList<string> DatasourceProviderIds =>
        _datasourceCatalog.CanonicalIds;
    public IReadOnlyList<MediaProviderCatalogEntry> DatasourceProviders =>
        _datasourceCatalog.ProviderEntries;

    /// <summary>Gets the localized language labels in the same order as LanguageCodes.</summary>
    public string[] LanguageOptions { get; } =
    [
        UiText.Get("ConfigLanguageEn"),
        UiText.Get("ConfigLanguageDe"),
        UiText.Get("ConfigLanguageFr"),
        UiText.Get("ConfigLanguageEs"),
        UiText.Get("ConfigLanguagePtBR"),
        UiText.Get("ConfigLanguageRu"),
        UiText.Get("ConfigLanguageZh"),
        UiText.Get("ConfigLanguageZhTW"),
        UiText.Get("ConfigLanguageJa"),
        UiText.Get("ConfigLanguageJaLatn"),
        UiText.Get("ConfigLanguageAf"),
        UiText.Get("ConfigLanguageSq"),
        UiText.Get("ConfigLanguageAr"),
        UiText.Get("ConfigLanguageHy"),
        UiText.Get("ConfigLanguageBg"),
        UiText.Get("ConfigLanguageCa"),
        UiText.Get("ConfigLanguageHr"),
        UiText.Get("ConfigLanguageCs"),
        UiText.Get("ConfigLanguageDa"),
        UiText.Get("ConfigLanguageNl"),
        UiText.Get("ConfigLanguageFi"),
        UiText.Get("ConfigLanguageFrCA"),
        UiText.Get("ConfigLanguageEl"),
        UiText.Get("ConfigLanguageHe"),
        UiText.Get("ConfigLanguageHi"),
        UiText.Get("ConfigLanguageHu"),
        UiText.Get("ConfigLanguageIs"),
        UiText.Get("ConfigLanguageId"),
        UiText.Get("ConfigLanguageIt"),
        UiText.Get("ConfigLanguageKo"),
        UiText.Get("ConfigLanguageLv"),
        UiText.Get("ConfigLanguageLt"),
        UiText.Get("ConfigLanguageMk"),
        UiText.Get("ConfigLanguageMs"),
        UiText.Get("ConfigLanguageYue"),
        UiText.Get("ConfigLanguageNo"),
        UiText.Get("ConfigLanguageFa"),
        UiText.Get("ConfigLanguagePl"),
        UiText.Get("ConfigLanguagePt"),
        UiText.Get("ConfigLanguageRo"),
        UiText.Get("ConfigLanguageSr"),
        UiText.Get("ConfigLanguageSk"),
        UiText.Get("ConfigLanguageSl"),
        UiText.Get("ConfigLanguageEsMX"),
        UiText.Get("ConfigLanguageSv"),
        UiText.Get("ConfigLanguageTh"),
        UiText.Get("ConfigLanguageTr"),
        UiText.Get("ConfigLanguageUk"),
        UiText.Get("ConfigLanguageVi")
    ];

    /// <summary>Gets the available episode ordering labels.</summary>
    public string[] EpisodeOrderOptions { get; } =
        [UiText.Get("ConfigAirdate"), "DVD", UiText.Get("ConfigAbsolute"), UiText.Get("ConfigDateTitle")];

    /// <summary>Gets the available match mode labels.</summary>
    public string[] MatchModeOptions { get; } =
        [UiText.Get("ConfigOpportunistic"), UiText.Get("ConfigStrict")];

    /// <summary>Gets the available rename action labels.</summary>
    public string[] RenameActionOptions { get; } =
    [
        UiText.Get("ConfigRename"),
        UiText.Get("ConfigCopy"),
        UiText.Get("ConfigKeeplink"),
        UiText.Get("ConfigSymlink"),
        UiText.Get("ConfigHardlink")
    ];

    /// <summary>Gets the available keyboard shortcut labels.</summary>
    public string[] KeyboardShortcutOptions { get; } =
        [UiText.Get("ConfigNone"), .. PresetShortcutPolicy.GetOptions().Skip(1)];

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

        var originalDatasource = preset.Datasource;
        var normalizedDatasource = NormalizeDatasource(originalDatasource);
        SelectedDatasourceIndex = Array.FindIndex(
            _datasourceValues,
            datasource => string.Equals(
                datasource,
                normalizedDatasource,
                StringComparison.OrdinalIgnoreCase));
        var isUnknown = !originalDatasource.Equals(
            "auto",
            StringComparison.OrdinalIgnoreCase) &&
            normalizedDatasource == "auto";
        if (SelectedDatasourceIndex < 0 || isUnknown)
        {
            SelectedDatasourceIndex = 0;
            DatasourceRecoveryMessage =
                UiText.Format("ConfigRecoverSource", preset.Datasource);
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

    private string NormalizeDatasource(string? datasource)
    {
        if (string.IsNullOrWhiteSpace(datasource))
            return "auto";

        var selection = _datasourceCatalog.Get(datasource);
        return selection.SelectionValue != "auto"
            ? selection.SelectionValue
            : _datasourceCatalog.FindProvider(datasource)?.Id ?? "auto";
    }

    private bool IsSelectedDatasource(string selectionValue) =>
        SelectedDatasourceIndex >= 0 &&
        SelectedDatasourceIndex < _datasourceValues.Length &&
        _datasourceValues[SelectedDatasourceIndex].Equals(
            selectionValue,
            StringComparison.OrdinalIgnoreCase);

    public bool IsDatasourceSelected(string selectionValue) =>
        IsSelectedDatasource(selectionValue);

    partial void OnSelectedDatasourceIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedDatasourceText));
        OnPropertyChanged(nameof(IsAutomaticDatasource));
        OnPropertyChanged(nameof(IsTvMazeDatasource));
        OnPropertyChanged(nameof(IsTmdbTvDatasource));
        OnPropertyChanged(nameof(IsTvDbDatasource));
        OnPropertyChanged(nameof(IsOmdbTvDatasource));
        OnPropertyChanged(nameof(IsImdbLocalDatasource));
        OnPropertyChanged(nameof(IsWikidataDatasource));
        OnPropertyChanged(nameof(IsTmdbMovieDatasource));
        OnPropertyChanged(nameof(IsOmdbMovieDatasource));
        OnPropertyChanged(nameof(IsAniListDatasource));
        OnPropertyChanged(nameof(IsJikanDatasource));
    }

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

    partial void OnRenamePatternChanged(string value)
    {
        if (_expressionPreview is not null)
            _expressionPreview.Expression = value;

        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(HasRenamePatternValidationError));
        OnPropertyChanged(nameof(IsRenamePatternValid));
        OnPropertyChanged(nameof(RenamePatternPreview));
        OnPropertyChanged(nameof(RenamePatternValidationMessage));
    }
}
