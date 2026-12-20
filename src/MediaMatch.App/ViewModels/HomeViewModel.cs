using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.Dialogs;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
#if !MEDIAMATH_TESTS
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

public enum RenamePrimaryAction
{
    AddFiles,
    Match,
    Apply
}

/// <summary>Pure presentation rules for the Home matching workflow.</summary>
public static class HomeWorkflowState
{
    public const double SafeInitialSelectionConfidence = 0.85;

    public const string UnavailableActionMessage =
        "The selected file action isn't available. Use Move, Copy, Hardlink, or Symlink.";

    public static bool CanMatch(int fileCount, bool isProcessing) =>
        fileCount > 0 && !isProcessing;

    public static bool IsSafeForInitialSelection(FileOrganizationResult result) =>
        result.Success &&
        result.Identity is not null &&
        result.MatchConfidence >= SafeInitialSelectionConfidence &&
        (result.Warnings is not { Count: > 0 });

    public static string FormatMatchAllGuidance(
        int fileCount,
        Func<string, string?>? resourceLookup = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fileCount);
        const string singleFallback = "Choose Match to preview 1 file.";
        const string pluralFallback = "Choose Match to preview all {0} files.";
        var template = fileCount == 1
            ? ResolveResource(
                "HomeMatchAllSingle",
                singleFallback,
                resourceLookup)
            : ResolveResource(
                "HomeMatchAllPlural",
                pluralFallback,
                resourceLookup);

        return fileCount == 1
            ? template
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                template,
                fileCount);
    }

    private static string ResolveResource(
        string resourceId,
        string fallback,
        Func<string, string?>? resourceLookup)
    {
        if (resourceLookup is null)
            return fallback;

        try
        {
            var value = resourceLookup(resourceId);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch (Exception ex) when (
            ex is System.Runtime.InteropServices.COMException
                or InvalidOperationException
                or FileNotFoundException)
        {
            return fallback;
        }
    }

    public static string FormatTestPlanResult(int validCount, int failedCount) =>
        $"Test Plan complete — {validCount} valid " +
        $"{(validCount == 1 ? "row" : "rows")}, {failedCount} failed " +
        $"{(failedCount == 1 ? "row" : "rows")}; no files changed.";

    public static bool CanApply(
        bool hasApprovedPlan,
        bool isProcessing,
        bool actionMatchesApprovedPlan,
        int selectedReviewedFileCount,
        bool isActionAvailable) =>
        hasApprovedPlan &&
        !isProcessing &&
        actionMatchesApprovedPlan &&
        selectedReviewedFileCount > 0 &&
        isActionAvailable;

    public static RenamePrimaryAction GetPrimaryAction(
        int fileCount,
        bool canApply) =>
        fileCount == 0
            ? RenamePrimaryAction.AddFiles
            : canApply
                ? RenamePrimaryAction.Apply
                : RenamePrimaryAction.Match;

    internal static bool NeedsOnlyMatchChoices(int matchedCount, int needsReviewCount, int matchChoiceCount) =>
        matchedCount == 0 && matchChoiceCount > 0 && matchChoiceCount == needsReviewCount;

    public static (string Title, string Message) GetGuidance(
        int fileCount,
        int matchedCount,
        int selectedReviewedFileCount,
        bool isProcessing,
        bool hasApprovedPlan,
        bool isActionAvailable,
        bool hasCompletedApplication = false,
        int needsReviewCount = 0,
        bool hasFailedApplication = false,
        bool failedTestPlan = false,
        bool canMatchFiles = true,
        bool hasExplicitSourceSelection = false,
        int alreadyOrganizedCount = 0,
        int matchChoiceCount = 0)
    {
        if (isProcessing)
            return ("Working", "Wait for the current operation to finish.");

        if (fileCount == 0)
            return ("Step 1 of 4: Add files", "Add files, then match, review, and apply.");

        if (!canMatchFiles)
        {
            if (hasCompletedApplication && !hasApprovedPlan)
                return ("Select source files",
                    "The reviewed plan was applied. Select at least one source file, then choose Match to create a new plan.");

            return ("Select source files",
                "Select at least one source file, then choose Match to generate a new preview.");
        }

        if (hasFailedApplication && !hasApprovedPlan)
            return (failedTestPlan ? "Test Plan failed" : "Apply failed",
                "Resolve the affected review rows, then Choose Match to create a new plan.");

        if (hasApprovedPlan &&
            matchedCount == 0 &&
            needsReviewCount == 0 &&
            alreadyOrganizedCount > 0)
        {
            return ("Already organized",
                "These files are already at their reviewed destinations, so there is nothing to apply. " +
                "Add other files or change the pattern or output folder, then choose Match.");
        }

        if (isActionAvailable && hasApprovedPlan &&
            NeedsOnlyMatchChoices(matchedCount, needsReviewCount, matchChoiceCount))
            return (matchChoiceCount == 1 ? "1 file needs a match" : $"{matchChoiceCount} files need a match",
                "Use Choose match on each flagged row to preview its new name.");

        if (matchedCount == 0 && hasApprovedPlan)
            return ("No valid matches", "Resolve or skip the review rows, then choose Match again.");

        if (matchedCount == 0)
            return ("Step 2 of 4: Match",
                hasExplicitSourceSelection
                    ? "Choose Match to generate a rename preview."
                    : GetMatchAllGuidance(fileCount));

        if (!isActionAvailable)
            return ("File action unavailable", UnavailableActionMessage);

        if (hasCompletedApplication && !hasApprovedPlan)
            return ("Completed", "The reviewed plan was applied. Choose Match to create a new plan.");

        if (!hasApprovedPlan)
            return ("New preview required", "Choose Match to create a new plan before applying.");

        if (matchedCount > 0 && needsReviewCount > 0)
            return ("Review required", "Apply is limited to valid rows. Resolve or skip the rows that need review.");

        if (selectedReviewedFileCount == 0)
            return ("Step 3 of 4: Review", "Tick at least one reviewed row to enable Apply.");

        var noun = selectedReviewedFileCount == 1 ? "row" : "rows";
        return ("Step 4 of 4: Apply", $"{selectedReviewedFileCount} reviewed {noun} selected. Apply will use the exact reviewed plan.");
    }

    public static string GetMatchAllGuidance(int fileCount)
    {
#if MEDIAMATH_TESTS
        return HomeWorkflowState.FormatMatchAllGuidance(fileCount);
#else
        return HomeWorkflowState.FormatMatchAllGuidance(
            fileCount,
            resourceId =>
            {
                var resourceFilePath =
                    Path.Combine(AppContext.BaseDirectory, "MediaMatch.App.pri");
                if (!File.Exists(resourceFilePath))
                    return null;

                var manager =
                    new Microsoft.Windows.ApplicationModel.Resources.ResourceManager(
                        resourceFilePath);
                return manager.MainResourceMap
                    .GetSubtree("Resources")
                    .GetValue(resourceId)
                    .ValueAsString;
            });
#endif
    }

    public static HomeWorkflowSeverity GetSeverity(
        int fileCount,
        int matchedCount,
        int selectedReviewedFileCount,
        bool isProcessing,
        bool hasApprovedPlan,
        bool isActionAvailable,
        bool hasCompletedApplication = false,
        int needsReviewCount = 0,
        bool hasFailedApplication = false,
        int alreadyOrganizedCount = 0,
        int matchChoiceCount = 0)
    {
        if (isProcessing || fileCount == 0)
            return HomeWorkflowSeverity.Informational;
        if (hasFailedApplication)
            return HomeWorkflowSeverity.Error;
        if (!hasApprovedPlan && !hasCompletedApplication)
            return HomeWorkflowSeverity.Informational;
        if (hasApprovedPlan &&
            matchedCount == 0 &&
            needsReviewCount == 0 &&
            alreadyOrganizedCount > 0)
            return HomeWorkflowSeverity.Informational;
        if (isActionAvailable && hasApprovedPlan &&
            NeedsOnlyMatchChoices(matchedCount, needsReviewCount, matchChoiceCount))
            return HomeWorkflowSeverity.Warning;
        if (!isActionAvailable || hasApprovedPlan && matchedCount == 0)
            return HomeWorkflowSeverity.Error;
        if (hasCompletedApplication && !hasApprovedPlan)
            return HomeWorkflowSeverity.Success;
        if (matchedCount > 0 && needsReviewCount > 0)
            return HomeWorkflowSeverity.Warning;
        if (hasApprovedPlan && matchedCount > 0 && needsReviewCount == 0)
            return HomeWorkflowSeverity.Success;
        return selectedReviewedFileCount > 0
            ? HomeWorkflowSeverity.Success
            : HomeWorkflowSeverity.Informational;
    }
}

/// <summary>Theme-independent severity derived by the authoritative workflow state.</summary>
public enum HomeWorkflowSeverity
{
    Informational,
    Success,
    Warning,
    Error
}
/// <summary>
/// ViewModel for the Home page — manages dual-pane file matching, rename, and undo.
/// </summary>
public partial class HomeViewModel : ViewModelBase, IHomePanelStatusProvider
{
    private readonly IBatchOperationService? _batchService;
    private readonly IUndoService? _undoService;
    private readonly IMatchingPipeline? _matchingPipeline;
    private readonly IRenamePreviewService? _previewService;
    private readonly ISettingsRepository? _settingsRepository;
    private readonly INavigationService? _navigationService;
    private readonly DatasourceMenuCatalog _datasourceCatalog;
    private readonly MediaFileDiscovery _mediaFileDiscovery;
    private readonly ProductionWorkflowSettings _workflowSettings;
    private readonly IChecksumService _checksumService;
    private readonly IMediaInfoService? _mediaInfoService;
    private readonly ILogger<HomeViewModel> _logger;
    private readonly Func<HistorySessionViewModel, Task<bool>> _confirmUndoSession;
    private readonly Func<int, Task<bool>> _confirmReplace;
#if !MEDIAMATH_TESTS
    private readonly IDialogService? _dialogService;
#endif
    private readonly SemaphoreSlim _dropBatchGate = new(1, 1);
    private readonly object _conflictComparisonTaskGate = new();
    private readonly HashSet<Task> _conflictComparisonTasks = [];
    private CancellationTokenSource? _batchCts;
    private NotificationService? _notificationService;
    private FileOrganizationPlan? _approvedPlan;
    private PreviewConfiguration? _previewConfiguration;
    private bool _hasCompletedApplication;
    private RenameAction? _failedAction;
    private bool _hasExplicitSourceSelection;
    private bool _updatingSelection;
    private int _activeOperations;
    private int _activeScans;
    private int _pendingDropBatches;
    private bool _autoMatchAfterDropBatch;
    private long _workflowVersion;
    private Guid? _completedBatchId;
    private string _completedOutputRoot = string.Empty;
    private int _completedItemCount;

    /// <summary>Left pane: original files loaded by the user.</summary>
    public ObservableCollection<FileItemViewModel> OriginalFiles { get; } = [];

    /// <summary>Right pane: matched/renamed file previews.</summary>
    public ObservableCollection<FileItemViewModel> MatchedFiles { get; } = [];

    /// <summary>One stable, virtualized row collection containing both Source and Matched data.</summary>
    public ObservableCollection<PairedReviewItemViewModel> PairedReviewRows { get; } = [];

    public PairedReviewLayout ReviewLayout { get; } = new();

    /// <summary>
    /// Handles ambiguous candidate review. Production uses the native selection
    /// dialog when this hook is not supplied.
    /// </summary>
    public Func<string, IReadOnlyList<MatchIdentity>, Task<MatchIdentity?>>?
        MatchCandidateSelector { get; set; }

    /// <summary>
    /// Handles exact provider-ID recovery. Production uses the native selection
    /// dialog when this hook is not supplied.
    /// </summary>
    public Func<string, IReadOnlyList<MatchIdentity>, MediaType, Task<MatchSelection?>>?
        MatchSelectionSelector { get; set; }

    /// <summary>Optional presenter for the fully populated native chooser model.</summary>
    internal Func<MatchSelectionViewModel, Task<MatchSelection?>>? MatchDialogPresenter { get; set; }

    /// <summary>Optional filename recovery prompt used by tests and alternate heads.</summary>
    public Func<FileItemViewModel, Task<string?>>? DestinationFileNameEditor { get; set; }

    /// <summary>Optional destination folder picker used by tests and alternate heads.</summary>
    public Func<FileItemViewModel, Task<string?>>? DestinationFolderSelector { get; set; }

    /// <summary>Optional completed-folder launcher used by tests and alternate heads.</summary>
    public Func<string, Task<bool>>? FolderOpener { get; set; }

    /// <summary>Optional confirmation override used by UI contract tests.</summary>
    public Func<HistorySessionViewModel, Task<bool>>? ConfirmUndoSessionOverride { get; set; }

    /// <summary>Optional replacement confirmation override used by UI contract tests.</summary>
    public Func<int, Task<bool>>? ConfirmReplaceOverride { get; set; }

    /// <summary>Legacy single collection for backward compatibility with tests.</summary>
    public ObservableCollection<FileItemViewModel> Files => OriginalFiles;

    /// <summary>Gets the batch progress tracker for rename operations.</summary>
    public BatchProgressViewModel BatchProgress { get; } = new();

    /// <summary>Gets or sets the currently selected folder path.</summary>
    [ObservableProperty]
    public partial string SelectedFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a batch operation is in progress.</summary>
    [ObservableProperty]
    public partial bool IsProcessing { get; set; }

    /// <summary>Gets or sets a value indicating whether the folder scan is in progress.</summary>
    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    /// <summary>Gets or sets the status bar message displayed to the user.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "No files loaded. Add files to begin.";

    /// <summary>Gets or sets whether the page's exact completed batch can be undone.</summary>
    [ObservableProperty]
    public partial bool CanUndo { get; set; }

    /// <summary>Gets the per-entry outcomes from the latest page undo.</summary>
    public ObservableCollection<string> LastUndoResults { get; } = [];

    /// <summary>Gets whether the page may undo its exact completed batch.</summary>
    public bool CanUndoLast => CanUndo && !IsProcessing;

    /// <summary>Gets the exact plan represented by the inline post-apply actions.</summary>
    public Guid? CompletedBatchId => _completedBatchId;

    /// <summary>Gets whether the page owns a completed mutation batch.</summary>
    public bool HasCompletedBatch => _completedBatchId.HasValue && _completedItemCount > 0;

    /// <summary>Gets whether completed items can be removed from this review.</summary>
    public bool CanClearCompleted => HasCompletedBatch && !IsProcessing;

    /// <summary>Gets whether the completed output root can be opened.</summary>
    public bool CanOpenCompletedFolder =>
        HasCompletedBatch &&
        !IsProcessing &&
        !string.IsNullOrWhiteSpace(_completedOutputRoot);

    /// <summary>Gets the concise status shown in the post-apply action strip.</summary>
    public string CompletedBatchSummary =>
        HasCompletedBatch
            ? $"{_completedItemCount} item{(_completedItemCount == 1 ? string.Empty : "s")} renamed"
            : string.Empty;

    /// <summary>Gets or sets the selected matching mode index.</summary>
    [ObservableProperty]
    public partial int SelectedModeIndex { get; set; }

    /// <summary>Gets or sets the selected rename action index.</summary>
    [ObservableProperty]
    public partial int SelectedRenameActionIndex { get; set; }

    /// <summary>Gets or sets the batch policy selected for occupied destinations.</summary>
    [ObservableProperty]
    public partial int SelectedConflictPolicyIndex { get; set; }

    /// <summary>Active match mode category: "none", "episode", "movie", "music", or "smart".</summary>
    [ObservableProperty]
    public partial string ActiveMatchMode { get; set; } = "none";

    /// <summary>Display label for the currently active datasource (e.g., "TheTVDB").</summary>
    [ObservableProperty]
    public partial string ActiveDatasourceLabel { get; set; } = "Auto";

    /// <summary>Stable datasource value used by the next Match operation.</summary>
    [ObservableProperty]
    public partial string ActiveDatasource { get; set; } = "auto";

    /// <summary>Whether a successful new drop should create a fresh preview.</summary>
    [ObservableProperty]
    public partial bool AutoMatchOnDrop { get; set; }

    /// <summary>Whether an effective datasource switch should create a fresh preview.</summary>
    [ObservableProperty]
    public partial bool AutoMatchOnDatasourceSwitch { get; set; }

    /// <summary>Gets the last datasource recovery warning for the active preset.</summary>
    [ObservableProperty]
    public partial string PresetDatasourceWarning { get; set; } = string.Empty;

    /// <summary>Whether a match mode is currently active.</summary>
    public bool HasActiveMatchMode => ActiveMatchMode != "none" && !string.IsNullOrEmpty(ActiveMatchMode);

    /// <summary>Display text for the active mode banner (e.g., "Episode Mode — TheTVDB").</summary>
    public string ActiveMatchModeDisplay => ActiveMatchMode switch
    {
        "episode" => $"Episode Mode · {ActiveDatasourceLabel}",
        "movie"   => $"Movie Mode · {ActiveDatasourceLabel}",
        "music"   => $"Music Mode · {ActiveDatasourceLabel}",
        "smart"   => $"Smart Mode · {ActiveDatasourceLabel}",
        _         => string.Empty
    };

    /// <summary>Glyph icon for the active match mode.</summary>
    public string ActiveMatchModeGlyph => ActiveMatchMode switch
    {
        "episode" => "\uE786",  // TV
        "movie"   => "\uE8B2",  // Video
        "music"   => "\uE8D6",  // Music
        "smart"   => "\uE945",  // Processing
        _         => string.Empty
    };

    partial void OnActiveMatchModeChanged(string value)
    {
        OnPropertyChanged(nameof(HasActiveMatchMode));
        OnPropertyChanged(nameof(ActiveMatchModeDisplay));
        OnPropertyChanged(nameof(ActiveMatchModeGlyph));
        OnPropertyChanged(nameof(CompactWorkflowTitle));
    }

    partial void OnActiveDatasourceLabelChanged(string value)
    {
        OnPropertyChanged(nameof(ActiveMatchModeDisplay));
        OnPropertyChanged(nameof(CompactWorkflowTitle));
        OnPropertyChanged(nameof(DatasourceButtonLabel));
    }

    partial void OnActiveDatasourceChanged(string value)
    {
        OnPropertyChanged(nameof(IsAutomaticDatasource));
        OnPropertyChanged(nameof(IsTvMazeDatasource));
        OnPropertyChanged(nameof(IsTvDbDatasource));
        OnPropertyChanged(nameof(IsTmdbTvDatasource));
        OnPropertyChanged(nameof(IsTmdbMovieDatasource));
        OnPropertyChanged(nameof(IsWikidataDatasource));
        OnPropertyChanged(nameof(IsOmdbTvDatasource));
        OnPropertyChanged(nameof(IsImdbLocalDatasource));
        OnPropertyChanged(nameof(IsOmdbMovieDatasource));
        OnPropertyChanged(nameof(IsAniListDatasource));
        OnPropertyChanged(nameof(IsJikanDatasource));
    }

    /// <summary>Saved presets loaded from settings.</summary>
    public ObservableCollection<PresetDefinitionSettings> Presets { get; } = [];

    /// <summary>Gets or sets the currently selected preset.</summary>
    [ObservableProperty]
    public partial PresetDefinitionSettings? SelectedPreset { get; set; }

    /// <summary>Gets whether a preset is currently active.</summary>
    public bool HasActivePreset => SelectedPreset is not null;

    /// <summary>Gets the display text for the Presets button (shows active preset name).</summary>
    public string PresetsButtonText => SelectedPreset is not null
        ? $"Preset: {SelectedPreset.Name}"
        : "Presets";
    /// <summary>Gets the number of files in the original files pane.</summary>
    public int FileCount => OriginalFiles.Count;

    /// <summary>Gets the number of successfully matched rows, excluding unresolved previews.</summary>
    public int MatchedCount => MatchedFiles.Count(file => file.IsMatched);

    /// <summary>Gets the number of unresolved rows that still need review.</summary>
    public int NeedsReviewCount => MatchedFiles.Count(file => file.NeedsReview);

    /// <summary>Gets a value indicating whether original files have been loaded.</summary>
    public bool HasFiles => OriginalFiles.Count > 0;

    /// <summary>Gets a value indicating whether the original files pane is empty.</summary>
    public bool HasNoFiles => OriginalFiles.Count == 0;

    /// <summary>Gets a value indicating whether matched files exist.</summary>
    public bool HasMatchedFiles => MatchedFiles.Count > 0;

    /// <summary>Gets a value indicating whether no matched files exist.</summary>
    public bool HasNoMatchedFiles => MatchedFiles.Count == 0;

    public bool HasReviewRows => MatchedFiles.Count > 0;

    /// <summary>Gets a value indicating whether the empty-state placeholder should be shown.</summary>
    public bool ShowEmptyState => HasNoFiles && !IsScanning;

    /// <summary>Gets a value indicating whether matching can start.</summary>
    public bool CanMatchFiles =>
        HomeWorkflowState.CanMatch(OriginalFiles.Count, IsProcessing) &&
        (!_hasExplicitSourceSelection || OriginalFiles.Any(file => file.IsSelected));

    /// <summary>Gets the checked state of the Source Files select-all control.</summary>
    public bool? AreAllOriginalFilesSelected =>
        SelectionState(OriginalFiles.Count(file => file.IsSelected), OriginalFiles.Count);

    /// <summary>Gets the number of matched rows currently approved by the user.</summary>
    public int SelectedReviewedFileCount =>
        MatchedFiles.Count(file =>
            file.IsSelected && file.IsMatched && file.IsPendingPreview);

    /// <summary>Gets whether any Matched Names row can be checked for Apply.</summary>
    public bool HasSelectableReviewedFiles =>
        HasFiles &&
        _approvedPlan is not null &&
        !IsProcessing &&
        MatchedFiles.Any(file => file.IsReadyPreview);

    /// <summary>Gets the checked state of the Matched Names select-all control.</summary>
    public bool? AreAllReviewedFilesSelected =>
        SelectionState(
            SelectedReviewedFileCount,
            MatchedFiles.Count(file => file.IsReadyPreview));

    /// <summary>Gets the checked state of the one inclusion control for each workflow stage.</summary>
    public bool? AreAllRowsIncluded => HasReviewRows
        ? AreAllReviewedFilesSelected
        : AreAllOriginalFilesSelected;

    /// <summary>Gets whether the unified select-all control has an includable row.</summary>
    public bool HasSelectableInclusionRows => HasReviewRows
        ? HasSelectableReviewedFiles
        : HasFiles;

    private static bool? SelectionState(int selected, int total) =>
        selected == 0 ? false : selected == total ? true : null;

    /// <summary>Gets a formatted display string showing original and matched file counts.</summary>
    public string FileCountDisplay =>
        $"{OriginalFiles.Count} file(s) | {MatchedCount} matched | " +
        $"{SelectedReviewedFileCount}/{MatchedFiles.Count(file => file.IsReadyPreview)} selected for Apply | " +
        $"{NeedsReviewCount} needs review";

    public string ShellStatusMessage => StatusMessage;

    public string ShellStatusMetrics => FileCountDisplay;

    public string ShellCompactStatusMetrics =>
        $"{OriginalFiles.Count} files · {MatchedCount} matched · " +
        $"{SelectedReviewedFileCount} selected · {NeedsReviewCount} to review";

    public bool ShellHasLoadedItems => OriginalFiles.Count > 0;

    public bool ShellStatusIsError => WorkflowSeverity == HomeWorkflowSeverity.Error;

    public bool ShellIsBusy => IsProcessing || IsScanning;

    public bool ShellIsLoading => IsScanning;

    /// <summary>Gets the datasource selector label, including its active value.</summary>
    public string DatasourceButtonLabel => $"Datasource: {ActiveDatasourceLabel}";

    public bool IsAutomaticDatasource => ActiveDatasource == "auto";
    public bool IsTvMazeDatasource => ActiveDatasource == "tvmaze";
    public bool IsTvDbDatasource => ActiveDatasource == "tvdb";
    public bool IsTmdbTvDatasource => ActiveDatasource == "tmdb_tv";
    public bool IsTmdbMovieDatasource => ActiveDatasource == "tmdb";
    public bool IsWikidataDatasource => ActiveDatasource == "wikidata";
    public bool IsOmdbTvDatasource => ActiveDatasource == "omdb_tv";
    public bool IsImdbLocalDatasource => ActiveDatasource == "imdb-local";
    public bool IsOmdbMovieDatasource => ActiveDatasource == "omdb";
    public bool IsAniListDatasource => ActiveDatasource == "anilist";
    public bool IsJikanDatasource => ActiveDatasource == "jikan";

    public DatasourceMenuItem AutomaticDatasource => _datasourceCatalog.Automatic;
    public DatasourceMenuItem TvMazeDatasource => _datasourceCatalog.Get("tvmaze");
    public DatasourceMenuItem TvDbDatasource => _datasourceCatalog.Get("tvdb");
    public DatasourceMenuItem TmdbTvDatasource => _datasourceCatalog.Get("tmdb_tv");
    public DatasourceMenuItem OmdbTvDatasource => _datasourceCatalog.Get("omdb_tv");
    public DatasourceMenuItem ImdbLocalDatasource => _datasourceCatalog.Get("imdb-local");
    public DatasourceMenuItem WikidataDatasource => _datasourceCatalog.Get("wikidata");
    public DatasourceMenuItem TmdbMovieDatasource => _datasourceCatalog.Get("tmdb");
    public DatasourceMenuItem OmdbMovieDatasource => _datasourceCatalog.Get("omdb");
    public DatasourceMenuItem AniListDatasource => _datasourceCatalog.Get("anilist");
    public DatasourceMenuItem JikanDatasource => _datasourceCatalog.Get("jikan");

    public string AutomaticDatasourceText => AutomaticDatasource.Text;
    public string TvMazeDatasourceText => TvMazeDatasource.Text;
    public string TvDbDatasourceText => TvDbDatasource.Text;
    public string TmdbTvDatasourceText => TmdbTvDatasource.Text;
    public string OmdbTvDatasourceText => OmdbTvDatasource.Text;
    public string ImdbLocalDatasourceText => ImdbLocalDatasource.Text;
    public string WikidataDatasourceText => WikidataDatasource.Text;
    public string TmdbMovieDatasourceText => TmdbMovieDatasource.Text;
    public string OmdbMovieDatasourceText => OmdbMovieDatasource.Text;
    public string AniListDatasourceText => AniListDatasource.Text;
    public string JikanDatasourceText => JikanDatasource.Text;

    /// <summary>Provider IDs exposed by the registry-backed Home datasource model.</summary>
    public IReadOnlyList<string> DatasourceProviderIds => _datasourceCatalog.CanonicalIds;
    public IReadOnlyList<MediaMatch.Application.Metadata.MediaProviderCatalogEntry>
        DatasourceProviders => _datasourceCatalog.ProviderEntries;

    /// <summary>Gets the supported transfer modes exposed by the Home page.</summary>
    public string[] RenameActionOptions { get; } =
        ["Move", "Copy", "Hardlink", "Symlink"];

    /// <summary>Gets the batch collision policies exposed above the reviewed plan.</summary>
    public string[] ConflictPolicyOptions { get; } =
        ["Ask", "Skip", "Auto-number", "Replace"];

    /// <summary>Gets the selected batch collision policy label.</summary>
    public string SelectedConflictPolicyLabel =>
        ConflictPolicyOptions[Math.Clamp(
            SelectedConflictPolicyIndex,
            0,
            ConflictPolicyOptions.Length - 1)];
    public string ConflictPolicyButtonLabel => $"Conflicts: {SelectedConflictPolicyLabel}";
    public bool IsAskConflictPolicy => SelectedConflictPolicyIndex == 0;
    public bool IsSkipConflictPolicy => SelectedConflictPolicyIndex == 1;
    public bool IsAutoNumberConflictPolicy => SelectedConflictPolicyIndex == 2;
    public bool IsReplaceConflictPolicy => SelectedConflictPolicyIndex == 3;
    public int DestinationConflictCount => MatchedFiles
        .Where(row => row.CanResolveConflict && row.DestinationFileExists)
        .Select(ConflictUnitKey)
        .Distinct(
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
        .Count();
    public bool CanApplyBatchConflictPolicy =>
        HasFiles &&
        _approvedPlan is not null &&
        SelectedConflictPolicyIndex != 0 &&
        DestinationConflictCount > 0 &&
        !IsProcessing;
    public string ApplyConflictPolicyLabel =>
        SelectedConflictPolicyIndex == 0
            ? "Apply selected policy"
            : $"Apply {SelectedConflictPolicyLabel} to {DestinationConflictCount} conflict{(DestinationConflictCount == 1 ? string.Empty : "s")}";

    /// <summary>Gets whether the reviewed plan currently contains unresolved disk conflicts.</summary>
    public bool HasDestinationConflicts =>
        MatchedFiles.Any(row =>
            row.CanResolveConflict &&
            row.DestinationFileExists);

    /// <summary>Gets the display label for the selected file action.</summary>
    public string SelectedRenameActionLabel => GetSelectedRenameAction() switch
    {
        RenameAction.Move => "Move",
        RenameAction.Copy => "Copy",
        RenameAction.Hardlink => "Hardlink",
        RenameAction.Symlink => "Symlink",
        RenameAction.Reflink => "ReFS Clone",
        RenameAction.Clone => "Auto Clone",
        RenameAction.Test => "Test",
        _ => "Move"
    };

    /// <summary>Gets the screen-reader label for the selected file action.</summary>
    public string SelectedRenameActionAutomationName =>
        $"File action: {SelectedRenameActionLabel}. {SelectedRenameActionDescription}";

    /// <summary>Gets capability and preservation guidance for the selected file action.</summary>
    public string SelectedRenameActionDescription => GetSelectedRenameAction() switch
    {
        RenameAction.Move =>
            "Moves each reviewed source to the destination and retains undo recovery.",
        RenameAction.Copy =>
            "Creates an independent copy and preserves the original.",
        RenameAction.Hardlink =>
            "Creates a hard link on the same volume only and preserves the original; unsupported volumes fail closed.",
        RenameAction.Symlink =>
            "Creates an explicit symbolic link and preserves the original; unavailable platforms fail closed.",
        _ => "Choose a supported file action."
    };

    /// <summary>Gets whether the reviewed plan can be applied with an available action.</summary>
    public bool CanApplyRenames =>
        HasFiles &&
        HomeWorkflowState.CanApply(
            _approvedPlan is not null,
            IsProcessing,
            _approvedPlan?.Action == GetSelectedRenameAction(),
            SelectedReviewedFileCount,
            IsSelectedRenameActionAvailable);

    /// <summary>Gets the single next-step action that should receive accent emphasis.</summary>
    public RenamePrimaryAction PrimaryAction =>
        HomeWorkflowState.GetPrimaryAction(OriginalFiles.Count, CanApplyRenames);

    /// <summary>Gets the Apply action label, including the exact reviewed selection count.</summary>
    public string ApplyButtonLabel => $"Apply ({SelectedReviewedFileCount})";

    /// <summary>Gets whether the selected action is available in this preview release.</summary>
    public bool IsSelectedRenameActionAvailable =>
        GetSelectedRenameAction() is RenameAction.Move
            or RenameAction.Copy
            or RenameAction.Hardlink
            or RenameAction.Symlink;

    /// <summary>Gets whether contextual availability guidance should be shown.</summary>
    public bool IsSelectedRenameActionUnavailable => !IsSelectedRenameActionAvailable;

    public bool IsMoveRenameAction => GetSelectedRenameAction() == RenameAction.Move;
    public bool IsCopyRenameAction => GetSelectedRenameAction() == RenameAction.Copy;
    public bool IsHardlinkRenameAction => GetSelectedRenameAction() == RenameAction.Hardlink;
    public bool IsSymlinkRenameAction => GetSelectedRenameAction() == RenameAction.Symlink;

    private int MatchChoiceCount => MatchedFiles.Count(file => file.NeedsOnlyMatchChoice);

    /// <summary>Gets the current workflow step title.</summary>
    public string WorkflowStepTitle => HomeWorkflowState.GetGuidance(
        OriginalFiles.Count,
        MatchedCount,
        SelectedReviewedFileCount,
        IsProcessing,
        _approvedPlan is not null,
        IsSelectedRenameActionAvailable,
        _hasCompletedApplication,
        NeedsReviewCount,
        _failedAction.HasValue,
        _failedAction == RenameAction.Test,
        CanMatchFiles,
        _hasExplicitSourceSelection && OriginalFiles.Any(file => !file.IsSelected),
        MatchedFiles.Count(file => file.IsAlreadyOrganized),
        MatchChoiceCount).Title;

    /// <summary>Gets inline guidance for the next workflow action.</summary>
    public string WorkflowGuidance => HomeWorkflowState.GetGuidance(
        OriginalFiles.Count,
        MatchedCount,
        SelectedReviewedFileCount,
        IsProcessing,
        _approvedPlan is not null,
        IsSelectedRenameActionAvailable,
        _hasCompletedApplication,
        NeedsReviewCount,
        _failedAction.HasValue,
        canMatchFiles: CanMatchFiles,
        hasExplicitSourceSelection:
            _hasExplicitSourceSelection && OriginalFiles.Any(file => !file.IsSelected),
        alreadyOrganizedCount: MatchedFiles.Count(file => file.IsAlreadyOrganized),
        matchChoiceCount: MatchChoiceCount).Message;

    /// <summary>Gets severity derived from the same state used by guidance and Apply.</summary>
    public HomeWorkflowSeverity WorkflowSeverity => HomeWorkflowState.GetSeverity(
        OriginalFiles.Count,
        MatchedCount,
        SelectedReviewedFileCount,
        IsProcessing,
        _approvedPlan is not null,
        IsSelectedRenameActionAvailable,
        _hasCompletedApplication,
        NeedsReviewCount,
        _failedAction.HasValue,
        MatchedFiles.Count(file => file.IsAlreadyOrganized),
        MatchChoiceCount);

    /// <summary>Gets the compact guidance title, including the active match mode when present.</summary>
    public string CompactWorkflowTitle => HasActiveMatchMode
        ? $"{ActiveMatchModeDisplay} — {WorkflowStepTitle}"
        : WorkflowStepTitle;

    /// <summary>
    /// Wires the notification service for operation feedback.
    /// </summary>
    public void SetNotificationService(NotificationService service)
    {
        _notificationService = service;
    }

    /// <summary>
    /// Design-time / test constructor (no services).
    /// </summary>
    public HomeViewModel() : this(null, null, null, null, null) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="HomeViewModel"/> class.
    /// </summary>
    /// <param name="batchService">The batch rename service.</param>
    /// <param name="undoService">The undo/redo journal service.</param>
    /// <param name="matchingPipeline">The metadata matching pipeline.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="settingsRepository">The settings repository for loading presets.</param>
    /// <param name="previewService">The immutable rename-plan preview service.</param>
    /// <param name="mediaFileDiscovery">The production media scanner.</param>
    /// <param name="workflowSettings">The production preset and pattern resolver.</param>
    /// <param name="confirmUndoSession">Optional session-revert confirmation used by tests.</param>
    public HomeViewModel(
        IBatchOperationService? batchService,
        IUndoService? undoService,
        IMatchingPipeline? matchingPipeline,
        ILogger<HomeViewModel>? logger,
        ISettingsRepository? settingsRepository = null,
        IRenamePreviewService? previewService = null,
        MediaFileDiscovery? mediaFileDiscovery = null,
        ProductionWorkflowSettings? workflowSettings = null,
        Func<HistorySessionViewModel, Task<bool>>? confirmUndoSession = null,
        IMediaProviderRegistry? providerRegistry = null,
        INavigationService? navigationService = null,
        IChecksumService? checksumService = null,
        IMediaInfoService? mediaInfoService = null,
        Func<int, Task<bool>>? confirmReplace = null
#if !MEDIAMATH_TESTS
        , IDialogService? dialogService = null
#endif
    )
    {
        _batchService = batchService;
        _undoService = undoService;
        _matchingPipeline = matchingPipeline;
        _settingsRepository = settingsRepository;
        _navigationService = navigationService;
        _checksumService = checksumService ?? new ChecksumService();
        _mediaInfoService = mediaInfoService;
        _datasourceCatalog = new DatasourceMenuCatalog(providerRegistry);
        _previewService = previewService;
        _mediaFileDiscovery = mediaFileDiscovery ??
            new MediaFileDiscovery(new MediaPathFilter());
        _workflowSettings = workflowSettings ??
            new ProductionWorkflowSettings(new MediaDetector());
        _logger = logger ?? NullLogger<HomeViewModel>.Instance;
#if !MEDIAMATH_TESTS
        _dialogService = dialogService;
#endif
        _confirmUndoSession = confirmUndoSession ?? ConfirmUndoSessionAsync;
#if MEDIAMATH_TESTS
        _confirmReplace = confirmReplace ?? (_ => Task.FromResult(false));
#else
        _confirmReplace = confirmReplace ?? ConfirmReplaceAsync;
#endif

        OriginalFiles.CollectionChanged += (_, args) =>
        {
            OnPropertyChanged(nameof(FileCount));
            OnPropertyChanged(nameof(HasFiles));
            OnPropertyChanged(nameof(HasNoFiles));
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(FileCountDisplay));
            if (args.OldItems is not null)
            {
                foreach (FileItemViewModel file in args.OldItems)
                    file.PropertyChanged -= OnOriginalRowPropertyChanged;
            }

            if (args.NewItems is not null)
            {
                foreach (FileItemViewModel file in args.NewItems)
                {
                    file.PropertyChanged -= OnOriginalRowPropertyChanged;
                    file.PropertyChanged += OnOriginalRowPropertyChanged;
                }

                if (args.NewItems.OfType<FileItemViewModel>().Any(file => file.IsSelected))
                    _hasExplicitSourceSelection = true;

                SyncSourceMatchStatuses(args.NewItems.OfType<FileItemViewModel>());
            }
            SyncPairedReviewRows();
            NotifyReviewStateChanged();
            OnPropertyChanged(nameof(AreAllOriginalFilesSelected));

            // Clear match mode indicator when all files are removed
            if (OriginalFiles.Count == 0)
            {
                ActiveMatchMode = "none";
                ActiveDatasource = "auto";
                ActiveDatasourceLabel = "Auto";
            }
        };

        MatchedFiles.CollectionChanged += (_, args) =>
        {
            if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset &&
                HasCompletedBatch)
            {
                foreach (var source in OriginalFiles.Where(row => row.IsCompleted))
                {
                    source.OriginalFileName = source.CurrentFileName;
                    source.OriginalFolder = source.CurrentFolder;
                    source.ClearCompletedState(restoreOriginalPath: false);
                }
                ResetCompletedBatch();
            }
            OnPropertyChanged(nameof(MatchedCount));
            OnPropertyChanged(nameof(NeedsReviewCount));
            OnPropertyChanged(nameof(HasMatchedFiles));
            OnPropertyChanged(nameof(HasNoMatchedFiles));
            OnPropertyChanged(nameof(FileCountDisplay));

            if (args.OldItems is not null)
            {
                foreach (FileItemViewModel file in args.OldItems)
                    file.PropertyChanged -= OnMatchedRowPropertyChanged;
            }

            if (args.NewItems is not null)
            {
                foreach (FileItemViewModel file in args.NewItems)
                {
                    file.PropertyChanged -= OnMatchedRowPropertyChanged;
                    file.PropertyChanged += OnMatchedRowPropertyChanged;
                }
            }

            SyncSourceMatchStatuses();
            SyncPairedReviewRows();
            NotifyReviewStateChanged();
            NotifyReviewSelectionChanged();
        };

        _ = LoadPresetsAsync();
    }

    private void OnOriginalRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_updatingSelection || e.PropertyName != nameof(FileItemViewModel.IsSelected))
            return;

        _hasExplicitSourceSelection = true;
        OnPropertyChanged(nameof(AreAllOriginalFilesSelected));
        NotifyReviewStateChanged();
    }

    private void OnMatchedRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FileItemViewModel.PreviewWarning):
            case nameof(FileItemViewModel.RetainedCandidates):
                if (sender is FileItemViewModel { ReviewState: MatchReviewState.Ambiguous })
                    NotifyWorkflowGuidanceChanged();
                break;
            case nameof(FileItemViewModel.IsSelected):
                if (_updatingSelection) return;
                if (sender is FileItemViewModel selectedRow)
                    SetReviewedUnitSelected(selectedRow, selectedRow.IsSelected);
                NotifyReviewSelectionChanged();
                NotifyReviewStateChanged();
                break;
            case nameof(FileItemViewModel.IsMatched):
            case nameof(FileItemViewModel.MatchConfidence):
            case nameof(FileItemViewModel.ReviewState):
            case nameof(FileItemViewModel.ApplicationState):
                if (e.PropertyName is nameof(FileItemViewModel.IsMatched)
                    or nameof(FileItemViewModel.ReviewState))
                {
                    OnPropertyChanged(nameof(MatchedCount));
                    OnPropertyChanged(nameof(NeedsReviewCount));
                    OnPropertyChanged(nameof(FileCountDisplay));
                }
                NotifyReviewSelectionChanged();
                if (sender is FileItemViewModel row && MatchedFiles.Contains(row))
                {
                    foreach (var source in OriginalFiles.Where(source =>
                                 source.RowId == row.RowId))
                    {
                        source.ApplySourceMatch(row);
                    }
                }
                NotifyReviewStateChanged();
                break;
            case nameof(FileItemViewModel.FilePath):
                if (sender is FileItemViewModel moved && MatchedFiles.Contains(moved))
                {
                    SyncSourceMatchStatuses();
                    SyncPairedReviewRows();
                }
                break;
        }
    }

    /// <summary>Mirrors each Matched Names row's state onto its Source Files row for accessible status.</summary>
    private void SyncSourceMatchStatuses(IEnumerable<FileItemViewModel>? sources = null)
    {
        var rowsById = MatchedFiles.ToDictionary(row => row.RowId);
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var sourceRows = OriginalFiles;

        AssociateImportedReviewRows(rowsById, comparer, sourceRows);
        foreach (var source in sources ?? OriginalFiles)
        {
            source.ApplySourceMatch(
                rowsById.TryGetValue(source.RowId, out var row) ? row : null);
        }
    }

    // Refresh, folder pickers and drops can overlap each other and an in-flight preview.
    // Superseding the plan does not mean that the old operation has finished unwinding.
    private void BeginProcessing(bool scanning = false)
    {
        if (Interlocked.Increment(ref _activeOperations) == 1)
            IsProcessing = true;
        if (scanning && Interlocked.Increment(ref _activeScans) == 1)
            IsScanning = true;
    }

    private void EndProcessing(bool scanning = false)
    {
        if (scanning && Interlocked.Decrement(ref _activeScans) == 0)
            IsScanning = false;
        if (Interlocked.Decrement(ref _activeOperations) == 0)
            IsProcessing = false;
    }

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    partial void OnSelectedRenameActionIndexChanged(int value)
    {
        var hadApprovedPlan = _approvedPlan is not null;
        var hadReviewedRows = MatchedFiles.Count > 0;
        InvalidateApprovedPlan();
        if (hadReviewedRows)
            MatchedFiles.Clear();
        OnPropertyChanged(nameof(SelectedRenameActionLabel));
        OnPropertyChanged(nameof(SelectedRenameActionDescription));
        OnPropertyChanged(nameof(SelectedRenameActionAutomationName));
        OnPropertyChanged(nameof(IsSelectedRenameActionAvailable));
        OnPropertyChanged(nameof(IsSelectedRenameActionUnavailable));
        OnPropertyChanged(nameof(IsMoveRenameAction));
        OnPropertyChanged(nameof(IsCopyRenameAction));
        OnPropertyChanged(nameof(IsHardlinkRenameAction));
        OnPropertyChanged(nameof(IsSymlinkRenameAction));
        NotifyReviewStateChanged();
        if (hadApprovedPlan || hadReviewedRows)
        {
            _notificationService?.Clear();
            StatusMessage = "File action changed. Regenerate the preview before applying.";
        }
    }

    partial void OnIsProcessingChanged(bool value)
    {
        NotifyReviewStateChanged();
        OnPropertyChanged(nameof(CanUndoLast));
        OnPropertyChanged(nameof(CanClearCompleted));
        OnPropertyChanged(nameof(CanOpenCompletedFolder));
        UndoLastCommand.NotifyCanExecuteChanged();
        ClearCompletedCommand.NotifyCanExecuteChanged();
        OpenCompletedFolderCommand.NotifyCanExecuteChanged();
        ApplyBatchConflictPolicyCommand.NotifyCanExecuteChanged();
    }

    partial void OnCanUndoChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUndoLast));
        UndoLastCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SelectRenameAction(string action)
    {
        var selected = action.ToUpperInvariant() switch
        {
            "MOVE" => RenameAction.Move,
            "COPY" => RenameAction.Copy,
            "HARDLINK" => RenameAction.Hardlink,
            "SYMLINK" => RenameAction.Symlink,
            _ => (RenameAction?)null
        };
        if (selected is not null)
            SelectedRenameActionIndex = Array.IndexOf(RenameActionValues, selected.Value);
    }

#if !MEDIAMATH_TESTS
    [RelayCommand]
    private async Task AddFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        SelectedFolder = folder.Path;
        BeginProcessing(scanning: true);
        StatusMessage = $"Scanning {folder.Name}...";

        try
        {
            await ScanFolderAsync(folder.Path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to scan folder {Folder}", folder.Path);
            StatusMessage = $"Error scanning folder: {ex.Message}";
            _notificationService?.ShowError($"Failed to scan folder: {ex.Message}");
        }
        finally
        {
            UpdateStatusMessage();
            EndProcessing(scanning: true);
        }
    }
#endif

    [RelayCommand]
    private void RemoveSelected(string? rowKey = null)
    {
        if (string.IsNullOrWhiteSpace(rowKey))
            return;

        var sourceToRemove = OriginalFiles
            .Where(file => string.Equals(
                file.RowKey,
                rowKey,
                StringComparison.OrdinalIgnoreCase))
            .ToList();
        var matchedToRemove = MatchedFiles
            .Where(file => string.Equals(
                file.RowKey,
                rowKey,
                StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (sourceToRemove.Count == 0 && matchedToRemove.Count == 0)
            return;

        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
        foreach (var file in sourceToRemove)
            OriginalFiles.Remove(file);
        foreach (var file in matchedToRemove)
            MatchedFiles.Remove(file);

        if (HasCompletedBatch)
        {
            _completedItemCount = MatchedFiles.Count(file => file.IsCompleted);
            if (_completedItemCount == 0)
                ResetCompletedBatch();
        }
        if (OriginalFiles.Count == 0)
            ResetSourceSelectionIntent();
        UpdateStatusMessage();
    }

#if !MEDIAMATH_TESTS
    [RelayCommand]
    private async Task AddFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        AddFiles(files.Select(f => f.Path));
        UpdateStatusMessage();
    }
#endif

    [RelayCommand]
    private void SelectAll() => SetOriginalFilesSelected(true);

    /// <summary>Sets every Source Files row to one selection state.</summary>
    public void SetOriginalFilesSelected(bool isSelected)
    {
        if (OriginalFiles.Count == 0) return;
        _hasExplicitSourceSelection = true;
        SetSelection(OriginalFiles, isSelected);
        OnPropertyChanged(nameof(AreAllOriginalFilesSelected));
        NotifyReviewStateChanged();
    }

    [RelayCommand(CanExecute = nameof(HasSelectableReviewedFiles))]
    private void SelectAllReviewed() => SetReviewedFilesSelected(true);

    /// <summary>Sets every selectable Matched Names row to one checked-for-Apply state.</summary>
    public void SetReviewedFilesSelected(bool isSelected)
    {
        if (isSelected && !HasSelectableReviewedFiles) return;
        SetSelection(MatchedFiles.Where(file => file.IsReadyPreview), isSelected);
        NotifyReviewSelectionChanged();
        NotifyReviewStateChanged();
    }

    /// <summary>Sets every row included in the current workflow stage.</summary>
    public void SetIncludedFilesSelected(bool isSelected)
    {
        if (HasReviewRows)
            SetReviewedFilesSelected(isSelected);
        else
            SetOriginalFilesSelected(isSelected);
    }

    private void SetReviewedUnitSelected(FileItemViewModel row, bool isSelected)
    {
        var unitMembers = row.UnitId == Guid.Empty
            ? [row]
            : MatchedFiles.Where(file => file.UnitId == row.UnitId).ToArray();
        SetSelection(unitMembers, isSelected);
    }

    private void SetSelection(IEnumerable<FileItemViewModel> files, bool selected)
    {
        // Update the aggregate checkbox and command states once, not for every file.
        _updatingSelection = true;
        try
        {
            foreach (var file in files)
                file.IsSelected = selected;
        }
        finally
        {
            _updatingSelection = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanMatchFiles))]
    private Task MatchAsync() =>
        MatchWithDatasourceOverrideAsync(ActiveDatasource);

    internal string? LastCancelledMatchPath { get; private set; }

    private async Task MatchWithDatasourceOverrideAsync(string? datasource)
    {
        if (IsProcessing)
            return;

        LastCancelledMatchPath = null;
        var filePaths = GetFilesToMatch();
        if (filePaths.Count == 0)
        {
            StatusMessage = "Select at least one source file to match.";
            return;
        }

        if (_previewService is null)
        {
            StatusMessage = "Preview service not available.";
            return;
        }

        if (!IsSelectedRenameActionAvailable)
        {
            StatusMessage = HomeWorkflowState.UnavailableActionMessage;
            return;
        }

        BeginProcessing();
        StatusMessage = "Matching files against metadata providers...";
        _notificationService?.Clear();
        InvalidateApprovedPlan();
        MatchedFiles.Clear();
        var workflowVersion = Interlocked.Read(ref _workflowVersion);

        try
        {
            var configuration = await GetPreviewConfigurationAsync(filePaths);
            var planItems = new List<FileOrganizationResult>();
            foreach (var group in filePaths.GroupBy(
                         path => (Pattern: configuration.Patterns[path], OutputRoot: configuration.RootFor(path))))
            {
                FileOrganizationPlan groupPlan;
                var options = new MatchingOptions(
                    datasource: string.IsNullOrWhiteSpace(datasource) ||
                        string.Equals(
                            datasource,
                            "auto",
                            StringComparison.OrdinalIgnoreCase)
                            ? null
                            : datasource) { DeferCompanionExpansion = true };
                if (_previewService is IOptionsRenamePreviewService operationPreview)
                {
                    groupPlan = await operationPreview.PreviewPlanAsync(
                        group.ToList(),
                        group.Key.Pattern,
                        group.Key.OutputRoot,
                        GetSelectedRenameAction(),
                        options,
                        CancellationToken.None);
                }
                else if (options.Datasource is null)
                {
                    groupPlan = await _previewService.PreviewPlanAsync(
                        group.ToList(),
                        group.Key.Pattern,
                        group.Key.OutputRoot,
                        GetSelectedRenameAction(),
                        CancellationToken.None);
                }
                else if (_previewService is IDatasourceRenamePreviewService datasourcePreview)
                {
                    groupPlan = await datasourcePreview.PreviewPlanAsync(
                        group.ToList(),
                        group.Key.Pattern,
                        group.Key.OutputRoot,
                        GetSelectedRenameAction(),
                        options.Datasource,
                        CancellationToken.None);
                }
                else
                {
                    throw new NotSupportedException(
                        $"Datasource '{datasource}' is not supported by the configured preview service.");
                }

                planItems.AddRange(groupPlan.Items.Select(configuration.ResolveDestination));
            }

            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                configuration.OutputRoot,
                GetSelectedRenameAction(),
                planItems);
            plan = await ReviewAmbiguousMatchesAsync(
                plan,
                configuration,
                workflowVersion,
                CancellationToken.None);
            if (!IsCurrentWorkflow(workflowVersion))
            {
                if (HasFiles && !IsScanning)
                    StatusMessage = "Files changed while matching. Choose Match to create a current preview.";
                return;
            }

            plan = CompanionPlanBuilder.Expand(
                plan,
                includeSubtitles: true,
                includeSidecars: true);
            plan = ValidatePlanSafety(plan).Plan;

            // Publish rows and queue their comparisons together before returning focus or going idle.
            await EnqueueAndWaitAsync(() =>
            {
                if (IsCurrentWorkflow(workflowVersion))
                    PublishInitialPreview(plan, configuration);
            });
            if (!IsCurrentWorkflow(workflowVersion))
                return;

            var previewCount = MatchedCount;
            var needsReview = NeedsReviewCount;
            var alreadyOrganizedCount = plan.Items.Count(item =>
                FileOrganizationNoOp.IsSameFileDestination(item, plan.Action) ||
                FileOrganizationNoOp.HasAlreadyOrganizedMessage(item));
            if (previewCount == 0 &&
                alreadyOrganizedCount == plan.Items.Count)
            {
                StatusMessage = FileOrganizationNoOp.Message;
                _notificationService?.ShowInfo(StatusMessage);
            }
            else if (HomeWorkflowState.NeedsOnlyMatchChoices(previewCount, needsReview, MatchChoiceCount))
            {
                // The persistent workflow bar owns the single actionable choice warning.
                StatusMessage = "No files changed.";
                _notificationService?.Clear();
            }
            else if (previewCount == 0)
            {
                StatusMessage = "No valid matches. Resolve or skip the review rows.";
                _notificationService?.ShowError(StatusMessage);
            }
            else if (needsReview > 0)
            {
                StatusMessage =
                    alreadyOrganizedCount > 0
                        ? $"Preview ready: {previewCount} valid; {alreadyOrganizedCount} already organized; {needsReview} need review. Only valid rows can be applied."
                        : $"{previewCount} valid; {needsReview} need review. Only valid rows can be applied.";
                _notificationService?.ShowWarning(StatusMessage);
            }
            else
            {
                StatusMessage = alreadyOrganizedCount > 0
                    ? $"Preview ready: {previewCount} valid; {alreadyOrganizedCount} already organized."
                    : $"Preview ready: {previewCount}/{plan.Items.Count} valid.";
                _notificationService?.ShowSuccess(StatusMessage);
            }
            NotifyReviewStateChanged();
        }
        catch (Exception ex)
        {
            if (!IsCurrentWorkflow(workflowVersion))
                return;
            _logger.LogError(ex, "Matching failed");
            StatusMessage = $"Match error: {ex.Message}";
            _notificationService?.ShowError($"Match error: {ex.Message}");
        }
        finally
        {
            EndProcessing();
        }
    }

    /// <summary>
    /// Builds a nonmutating Rename review from one explicitly selected Episodes series.
    /// </summary>
    /// <returns>The first staged match, or null for a busy, superseded, or unsuccessful handoff.</returns>
    public async Task<FileItemViewModel?> PreviewEpisodesHandoffAsync(
        EpisodesRenameHandoffEventArgs handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        if (ShellIsBusy)
            return null;

        if (_previewService is not IOptionsRenamePreviewService previewService)
        {
            StatusMessage =
                "Episode handoff preview is unavailable for this matching pipeline.";
            return null;
        }

        if (!IsSelectedRenameActionAvailable)
        {
            StatusMessage = HomeWorkflowState.UnavailableActionMessage;
            return null;
        }

        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var handedOffPaths = handoff.LoadedFiles.ToHashSet(comparer);
        var loadedPaths = OriginalFiles
            .Select(file => file.FilePath)
            .Where(path =>
                handedOffPaths.Contains(path) &&
                File.Exists(path))
            .ToArray();
        var compatiblePaths = loadedPaths
            .Where(path => IsEpisodeHandoffCompatible(path, handoff))
            .ToArray();
        var incompatibleCount = loadedPaths.Length - compatiblePaths.Length;

        _notificationService?.Clear();
        InvalidateApprovedPlan();
        MatchedFiles.Clear();
        if (compatiblePaths.Length == 0)
        {
            StatusMessage =
                "No loaded files have a season/episode identity compatible with the selected series.";
            _notificationService?.ShowError(StatusMessage);
            return null;
        }

        var workflowVersion = Interlocked.Read(ref _workflowVersion);
        var action = GetSelectedRenameAction();
        var preparing = $"Preparing an episode preview for \"{handoff.Series.Name}\"...";
        BeginProcessing();
        StatusMessage = preparing;
        try
        {
            var configuration = await GetPreviewConfigurationAsync(compatiblePaths);
            var mediaType = string.Equals(
                    handoff.ProviderName,
                    "AniDB",
                    StringComparison.OrdinalIgnoreCase)
                ? MediaType.Anime
                : MediaType.TvSeries;
            var selection = new MatchSelection(
                handoff.ProviderName,
                handoff.Series.StableId,
                title: handoff.Series.Name,
                year: handoff.SeriesInfo.StartDate?.Year,
                mediaType: mediaType);
            var options = new MatchingOptions(
                mediaType: mediaType,
                selection: selection,
                episodeSeriesContext: new EpisodeSeriesContext(
                    handoff.ProviderName,
                    handoff.Series,
                    handoff.SeriesInfo,
                    handoff.Episodes)) { DeferCompanionExpansion = true };
            var planItems = new List<FileOrganizationResult>();
            foreach (var group in compatiblePaths.GroupBy(
                         path => (Pattern: configuration.Patterns[path], OutputRoot: configuration.RootFor(path))))
            {
                if (!IsCurrentWorkflow(workflowVersion))
                    return null;

                var groupPlan = await previewService.PreviewPlanAsync(
                    group.ToList(),
                    group.Key.Pattern,
                    group.Key.OutputRoot,
                    action,
                    options,
                    CancellationToken.None);
                planItems.AddRange(
                    groupPlan.Items.Select(configuration.ResolveDestination));
            }

            if (!IsCurrentWorkflow(workflowVersion))
                return null;

            var plan = CompanionPlanBuilder.Expand(
                new FileOrganizationPlan(
                    Guid.NewGuid(),
                    configuration.OutputRoot,
                    action,
                    planItems),
                includeSubtitles: true,
                includeSidecars: true);
            plan = ValidatePlanSafety(plan).Plan;
            PublishInitialPreview(plan, configuration);
            var firstMatch = MatchedFiles.FirstOrDefault(row => row.IsMatched);
            var previewCount = MatchedCount;
            var alreadyOrganizedCount = plan.Items.Count(item =>
                FileOrganizationNoOp.IsSameFileDestination(item, plan.Action) ||
                FileOrganizationNoOp.HasAlreadyOrganizedMessage(item));
            var skippedText = incompatibleCount > 0
                ? $"; {incompatibleCount} incompatible file(s) were not associated"
                : string.Empty;
            StatusMessage = previewCount == 0 &&
                alreadyOrganizedCount == plan.Items.Count
                ? FileOrganizationNoOp.Message
                : previewCount == 0
                ? $"No valid matches for \"{handoff.Series.Name}\"{skippedText}. Review the file conflicts."
                : alreadyOrganizedCount > 0
                    ? $"Episode preview: {previewCount} valid; {alreadyOrganizedCount} already organized for \"{handoff.Series.Name}\"{skippedText}. Review before applying."
                    : $"Episode preview: {previewCount}/{plan.Items.Count} valid for \"{handoff.Series.Name}\"{skippedText}. Review before applying.";
            if (previewCount > 0 && incompatibleCount > 0)
                _notificationService?.ShowWarning(StatusMessage);
            else
                PublishPlanOutcome(plan, StatusMessage);
            NotifyReviewStateChanged();
            return firstMatch;
        }
        catch (Exception ex)
        {
            if (!IsCurrentWorkflow(workflowVersion))
                return null;

            _logger.LogError(
                ex,
                "Episode handoff preview failed for {SeriesName}",
                handoff.Series.Name);
            StatusMessage = $"Episode preview error: {ex.Message}";
            _notificationService?.ShowError(StatusMessage);
            return null;
        }
        finally
        {
            if (!IsCurrentWorkflow(workflowVersion) && StatusMessage == preparing)
                StatusMessage = "Rename settings changed. Send the episodes again to create a current preview.";
            EndProcessing();
        }
    }

    private static bool IsEpisodeHandoffCompatible(
        string filePath,
        EpisodesRenameHandoffEventArgs handoff)
    {
        var identity = EpisodeIdentityHint.Parse(filePath);
        if (!identity.HasIdentity || identity.Match(handoff.Episodes) is null)
            return false;

        if (string.IsNullOrWhiteSpace(identity.SeriesTitle))
            return true;

        var names = new List<string> { handoff.Series.Name };
        if (!string.IsNullOrWhiteSpace(handoff.SeriesInfo.Name))
            names.Add(handoff.SeriesInfo.Name);
        if (handoff.Series.AliasNames is not null)
            names.AddRange(handoff.Series.AliasNames);
        if (handoff.SeriesInfo.AliasNames is not null)
            names.AddRange(handoff.SeriesInfo.AliasNames);
        var parsedTitle = Normalization.NormalizeName(identity.SeriesTitle);
        return names
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(Normalization.NormalizeName)
            .Any(name => string.Equals(
                name,
                parsedTitle,
                StringComparison.Ordinal));
    }

    private async Task<FileOrganizationPlan> ReviewAmbiguousMatchesAsync(
        FileOrganizationPlan plan,
        PreviewConfiguration configuration,
        long workflowVersion,
        CancellationToken ct)
    {
        if (_previewService is not IMatchSelectionPreviewService selectionPreview)
            return plan;

        var reviewedItems = plan.Items.ToList();
        for (var index = 0; index < reviewedItems.Count; index++)
        {
            if (!IsCurrentWorkflow(workflowVersion))
                break;
            var preview = reviewedItems[index];
            if (preview.Candidates is not { Count: > 1 })
                continue;

            var selection = await SelectMatchSelectionAsync(
                    preview.OriginalPath,
                    preview.Candidates,
                    preview.MediaType,
                    ct)
                .ConfigureAwait(true);
            if (!IsCurrentWorkflow(workflowVersion))
                break;
            if (selection is null)
            {
                LastCancelledMatchPath = preview.OriginalPath;
                continue;
            }

            var selected = await selectionPreview
                .PreviewSelectedAsync(
                    preview.OriginalPath,
                    selection,
                    configuration.Patterns[preview.OriginalPath],
                    configuration.RootFor(preview.OriginalPath),
                    ct)
                .ConfigureAwait(true);
            reviewedItems[index] = configuration.ResolveDestination(selected);
        }

        return plan with { Items = reviewedItems };
    }

    private async Task<MatchSelection?> SelectMatchSelectionAsync(
        string filePath,
        IReadOnlyList<MatchIdentity> candidates,
        MediaType mediaType,
        CancellationToken ct,
        bool providerIdOnly = false)
    {
        ct.ThrowIfCancellationRequested();
        var previousStatus = StatusMessage;
        var pair = ReviewShortcutOrigin.FindByCurrentPath(PairedReviewRows, filePath);
        var sourceLabel = pair?.HasDuplicateSourceName == true ? filePath : Path.GetFileName(filePath);
        var prompt = $"Waiting for match selection for {sourceLabel}...";
        StatusMessage = prompt;
        try
        {
            if (MatchSelectionSelector is not null)
            {
                return await MatchSelectionSelector(filePath, candidates, mediaType);
            }

            if (MatchCandidateSelector is not null)
            {
                var candidate = await MatchCandidateSelector(filePath, candidates);
                return candidate is null ? null : MatchSelection.FromIdentity(candidate);
            }

            var suggestions = candidates
                .Select(identity => new MatchSuggestion(
                    identity.ProviderSource,
                    identity.Confidence ?? 0,
                    identity.Title,
                    identity.Year,
                    identity.DisplayText,
                    identity.ProviderId,
                    identity.Network,
                    identity.Country,
                    identity.Synopsis,
                    identity.PosterUrl,
                    identity.ProviderKey))
                .ToList();
            return await ShowMatchSelectionDialogAsync(
                sourceLabel,
                suggestions,
                mediaType,
                providerIdOnly);
        }
        finally
        {
            if (StatusMessage == prompt)
                StatusMessage = previousStatus;
        }
    }

    [RelayCommand(CanExecute = nameof(CanChooseMatch))]
    private Task ChooseMatchAsync(FileItemViewModel? row) =>
        RecoverMatchAsync(row, providerIdOnly: false);

    [RelayCommand(CanExecute = nameof(CanMatchByProviderId))]
    private Task MatchByProviderIdAsync(FileItemViewModel? row) =>
        RecoverMatchAsync(row, providerIdOnly: true);

    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private async Task EditDestinationFileNameAsync(FileItemViewModel? row)
    {
        if (row is null) return;
        var fileName = DestinationFileNameEditor is not null
            ? await DestinationFileNameEditor(row)
            : await PromptForDestinationFileNameAsync(row);
        if (fileName is not null)
            UpdateReviewedDestination(row, fileName, row.PreviewDestinationFolder);
    }

    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private async Task ChooseDestinationFolderAsync(FileItemViewModel? row)
    {
        if (row is null) return;
        var folder = DestinationFolderSelector is not null
            ? await DestinationFolderSelector(row)
            : await PromptForDestinationFolderAsync(row);
        if (folder is not null)
            UpdateReviewedDestination(row, row.PreviewDestinationFileName, folder);
    }

    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private void SkipReviewedUnit(FileItemViewModel? row)
    {
        if (row is null ||
            _approvedPlan is null ||
            !TryResolveRecoveryTarget(row, out var primary))
        {
            return;
        }

        var plan = MarkUnitSkipped(_approvedPlan, primary);
        _approvedPlan = plan.Items.All(IsSkipped) ? null : plan;
        RefreshPreviewRows(plan, UnitPaths(plan, primary));
        StatusMessage =
            $"Skipped {Path.GetFileName(primary.OriginalPath)} and its reviewed companion files.";
        _notificationService?.Clear();
        PublishPlanOutcome(plan, StatusMessage);
        NotifyReviewStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private async Task AutoNumberReviewedUnitAsync(FileItemViewModel? row) =>
        await ResolveReviewedConflictAsync(row, ConflictResolution.AutoNumber);

    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private async Task ReplaceReviewedUnitAsync(FileItemViewModel? row)
    {
        if (row is null || IsProcessing)
            return;

        var workflowVersion = Interlocked.Read(ref _workflowVersion);
        using var cts = new CancellationTokenSource();
        _batchCts = cts;
        BeginProcessing();
        BatchProgress.IsRunning = true;
        BatchProgress.Update(1, 0, 0, row.DisplayDestinationFileName);
        try
        {
            var result = await ResolveReviewedConflictAsync(row, ConflictResolution.Replace, cts.Token);
            if (result == ConflictReviewResult.Resolved && IsCurrentWorkflow(workflowVersion))
            {
                BatchProgress.Update(1, 1, 0, null);
                StatusMessage =
                    "Replacement reviewed. Apply will require a final confirmation and preserve the existing file for undo.";
                _notificationService?.ShowWarning(StatusMessage);
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsCurrentWorkflow(workflowVersion))
                return;
            StatusMessage = "Replace review cancelled. The plan was not changed.";
            _notificationService?.ShowInfo(StatusMessage);
        }
        finally
        {
            BatchProgress.IsRunning = false;
            if (ReferenceEquals(_batchCts, cts))
                _batchCts = null;
            EndProcessing();
        }
    }

    /// <summary>Applies the selected batch policy to every currently unresolved conflict.</summary>
    [RelayCommand(CanExecute = nameof(CanApplyBatchConflictPolicy))]
    public async Task ApplyBatchConflictPolicyAsync()
    {
        if (_approvedPlan is null || IsProcessing)
        {
            return;
        }

        var policy = SelectedConflictPolicyIndex switch
        {
            1 => ConflictResolution.Skip,
            2 => ConflictResolution.AutoNumber,
            3 => ConflictResolution.Replace,
            _ => ConflictResolution.Ask
        };
        var conflictRows = MatchedFiles
            .Where(row => row.CanResolveConflict && row.DestinationFileExists)
            .GroupBy(ConflictUnitKey)
            .Select(group => group.First())
            .ToArray();
        if (conflictRows.Length == 0)
            return;

        var workflowVersion = Interlocked.Read(ref _workflowVersion);
        using var cts = new CancellationTokenSource();
        _batchCts = cts;
        BeginProcessing();
        BatchProgress.IsRunning = true;
        BatchProgress.Update(conflictRows.Length, 0, 0, null);
        var completed = 0;
        var resolvedUnits = new HashSet<string>(
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        try
        {
            foreach (var row in conflictRows)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (!TryResolveRecoveryTarget(row, out var primary))
                    continue;
                var unitKey = primary.UnitId == Guid.Empty
                    ? $"path:{Path.GetFullPath(primary.OriginalPath)}"
                    : $"unit:{primary.UnitId:N}";
                if (resolvedUnits.Add(unitKey))
                {
                    var result = await ResolveReviewedConflictAsync(row, policy, cts.Token);
                    if (result == ConflictReviewResult.Superseded || !IsCurrentWorkflow(workflowVersion))
                        return;
                    completed++;
                    BatchProgress.Update(
                        conflictRows.Length,
                        completed,
                        0,
                        row.DisplayDestinationFileName);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsCurrentWorkflow(workflowVersion))
                return;
            StatusMessage = "Batch conflict review cancelled. Earlier reviewed choices were preserved.";
            _notificationService?.ShowInfo(StatusMessage);
        }
        finally
        {
            BatchProgress.IsRunning = false;
            if (ReferenceEquals(_batchCts, cts))
                _batchCts = null;
            EndProcessing();
        }
    }

    [RelayCommand]
    private Task SelectBatchConflictPolicyAsync(string policy)
    {
        SelectedConflictPolicyIndex = policy.ToUpperInvariant() switch
        {
            "SKIP" => 1,
            "AUTO-NUMBER" => 2,
            "REPLACE" => 3,
            _ => 0
        };
        OnPropertyChanged(nameof(SelectedConflictPolicyLabel));
        OnPropertyChanged(nameof(ConflictPolicyButtonLabel));
        OnPropertyChanged(nameof(IsAskConflictPolicy));
        OnPropertyChanged(nameof(IsSkipConflictPolicy));
        OnPropertyChanged(nameof(IsAutoNumberConflictPolicy));
        OnPropertyChanged(nameof(IsReplaceConflictPolicy));
        if (SelectedConflictPolicyIndex == 0)
        {
            StatusMessage =
                "Ask is the default no-clobber policy. Existing row choices were not changed.";
            OnPropertyChanged(nameof(ApplyConflictPolicyLabel));
            OnPropertyChanged(nameof(CanApplyBatchConflictPolicy));
            ApplyBatchConflictPolicyCommand.NotifyCanExecuteChanged();
            return Task.CompletedTask;
        }

        StatusMessage =
            $"Apply {SelectedConflictPolicyLabel} to the unresolved destination conflicts when ready.";
        OnPropertyChanged(nameof(ApplyConflictPolicyLabel));
        OnPropertyChanged(nameof(CanApplyBatchConflictPolicy));
        ApplyBatchConflictPolicyCommand.NotifyCanExecuteChanged();
        return Task.CompletedTask;
    }

    private enum ConflictReviewResult { Resolved, Blocked, Superseded }

    private async Task<ConflictReviewResult> ResolveReviewedConflictAsync(
        FileItemViewModel? row,
        ConflictResolution policy,
        CancellationToken ct = default)
    {
        // A batch creates a new immutable plan after each unit. Evidence belongs only
        // to the exact plan that supplied this unit's paths, even within one generation.
        var workflowVersion = Interlocked.Read(ref _workflowVersion);
        if (row is null ||
            _approvedPlan is not { } plan ||
            !TryResolveRecoveryTarget(plan, row.FilePath, out var primary))
        {
            return ConflictReviewResult.Blocked;
        }

        FileOrganizationPlan updated;
        if (policy == ConflictResolution.Skip)
        {
            updated = MarkUnitSkipped(plan, primary);
        }
        else
        {
            var unit = UnitItems(plan, primary).ToList();
            var resolved = new Dictionary<string, FileOrganizationResult>(
                OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal);
            var autoNumberedPaths = policy == ConflictResolution.AutoNumber
                ? ConflictResolutionService.FindAutoNumberedUnitPaths(
                    plan,
                    unit,
                    primary)
                : null;
            foreach (var item in unit)
            {
                if (item.NewPath is null)
                    continue;

                if (policy == ConflictResolution.AutoNumber)
                {
                    var path = autoNumberedPaths![item.OriginalPath];
                    resolved[item.OriginalPath] = item with
                    {
                        NewPath = path,
                        Success = true,
                        ConflictResolution = policy,
                        ExistingDestinationSha256 = null,
                        ReviewedSourceSha256 = null,
                        Warnings = RemoveSafetyWarnings(item.Warnings)
                    };
                    continue;
                }

                var conflicts =
                    await Task.Run(
                        () => File.Exists(item.NewPath) || Directory.Exists(item.NewPath),
                        ct) &&
                    !PathsReferToSameLocation(item.OriginalPath, item.NewPath);
                if (!IsCurrentPlan(workflowVersion, plan))
                    return ConflictReviewResult.Superseded;
                ct.ThrowIfCancellationRequested();
                if (!conflicts)
                {
                    resolved[item.OriginalPath] = item with
                    {
                        ConflictResolution = ConflictResolution.Ask,
                        Success = true,
                        Warnings = RemoveSafetyWarnings(item.Warnings)
                    };
                    continue;
                }

                if (policy == ConflictResolution.Replace)
                {
                    string existingHash;
                    string sourceHash;
                    try
                    {
                        existingHash = await _checksumService
                            .ComputeAsync(
                                item.NewPath,
                                ChecksumAlgorithm.Sha256,
                                ct: ct);
                        if (!IsCurrentPlan(workflowVersion, plan))
                            return ConflictReviewResult.Superseded;
                        ct.ThrowIfCancellationRequested();
                        sourceHash = await _checksumService
                            .ComputeAsync(
                                item.OriginalPath,
                                ChecksumAlgorithm.Sha256,
                                ct: ct);
                        if (!IsCurrentPlan(workflowVersion, plan))
                            return ConflictReviewResult.Superseded;
                        ct.ThrowIfCancellationRequested();
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (!IsCurrentPlan(workflowVersion, plan))
                            return ConflictReviewResult.Superseded;
                        _logger.LogWarning(
                            ex,
                            "Replacement evidence could not be captured for {Destination}",
                            item.NewPath);
                        StatusMessage =
                            $"Replace blocked for {Path.GetFileName(item.NewPath)} because its contents could not be reviewed.";
                        _notificationService?.ShowError(StatusMessage);
                        return ConflictReviewResult.Blocked;
                    }

                    resolved[item.OriginalPath] = item with
                    {
                        Success = true,
                        ConflictResolution = policy,
                        ExistingDestinationSha256 = existingHash,
                        ReviewedSourceSha256 = sourceHash,
                        Warnings = RemoveSafetyWarnings(item.Warnings)
                    };
                }
            }

            updated = plan with
            {
                Items = plan.Items
                    .Select(item => resolved.GetValueOrDefault(item.OriginalPath) ?? item)
                    .ToList()
            };
        }

        var validated = ValidatePlanSafety(updated);
        if (!IsCurrentPlan(workflowVersion, plan))
            return ConflictReviewResult.Superseded;
        ct.ThrowIfCancellationRequested();
        _approvedPlan = validated.Plan;
        RefreshPreviewRows(validated.Plan, UnitPaths(validated.Plan, primary));
        var unitResolved = UnitItems(validated.Plan, primary)
            .All(item => item.Success || IsSkipped(item));
        if (!unitResolved)
        {
            StatusMessage =
                $"Could not resolve the full reviewed unit for {Path.GetFileName(primary.OriginalPath)}. Check its conflict details before applying.";
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return ConflictReviewResult.Blocked;
        }

        StatusMessage = policy switch
        {
            ConflictResolution.AutoNumber =>
                "Conflict resolved with the first available (n) destination. Review the numbered paths before applying.",
            ConflictResolution.Replace =>
                "Existing content is marked for reviewed replacement. Final confirmation is required before Apply.",
            ConflictResolution.Skip =>
                "The conflicted reviewed unit was skipped.",
            _ => "Conflict remains unresolved."
        };
        NotifyReviewStateChanged();
        return ConflictReviewResult.Resolved;
    }

    private static string ConflictUnitKey(FileItemViewModel row) =>
        row.UnitId == Guid.Empty
            ? $"path:{row.FilePath}"
            : $"unit:{row.UnitId:N}";

    private async Task RecoverMatchAsync(
        FileItemViewModel? row,
        bool providerIdOnly)
    {
        var workflowVersion = Interlocked.Read(ref _workflowVersion);
        if (row is null ||
            _approvedPlan is not { } plan ||
            !TryResolveRecoveryTarget(plan, row.FilePath, out var primary) ||
            _previewService is not IMatchSelectionPreviewService selectionPreview ||
            _previewConfiguration is not { } configuration ||
            !configuration.Patterns.TryGetValue(primary.OriginalPath, out var pattern))
        {
            StatusMessage = "This reviewed row is not available for match recovery.";
            return;
        }

        var candidates = primary.Candidates ??
            (primary.Identity is null
                ? Array.Empty<MatchIdentity>()
                : [primary.Identity]);
        BeginProcessing();

        try
        {
            var selection = await SelectMatchSelectionAsync(
                    primary.OriginalPath,
                    candidates,
                    primary.MediaType,
                    CancellationToken.None,
                    providerIdOnly)
                .ConfigureAwait(true);
            if (selection is null || !IsCurrentPlan(workflowVersion, plan))
                return;

            var exactPreview = await selectionPreview
                .PreviewSelectedAsync(
                    primary.OriginalPath,
                    selection,
                    pattern,
                    configuration.RootFor(primary.OriginalPath),
                    CancellationToken.None)
                .ConfigureAwait(true);
            if (!IsCurrentPlan(workflowVersion, plan))
                return;
            exactPreview = configuration.ResolveDestination(exactPreview);
            if (!exactPreview.Success ||
                exactPreview.Identity is null ||
                string.IsNullOrWhiteSpace(exactPreview.NewPath))
            {
                var error = exactPreview.Warnings.FirstOrDefault() ??
                    "The provider ID did not produce an exact match.";
                StatusMessage = $"Provider ID preview failed: {error}";
                _notificationService?.ShowError(StatusMessage);
                return;
            }

            var (updatedPlan, resetPaths) = ReplaceReviewedUnit(
                plan,
                primary,
                exactPreview);
            var validated = ValidatePlanSafety(updatedPlan);
            _approvedPlan = validated.Plan;
            RefreshPreviewRows(validated.Plan, resetPaths);
            StatusMessage =
                providerIdOnly
                    ? $"Provider ID matched {Path.GetFileName(primary.OriginalPath)}. Review the updated unit before applying."
                    : $"Selected a match for {Path.GetFileName(primary.OriginalPath)}. Review the updated unit before applying.";
            PublishPlanOutcome(validated.Plan, StatusMessage);
            NotifyReviewStateChanged();
        }
        catch (Exception ex)
        {
            if (!IsCurrentPlan(workflowVersion, plan))
                return;
            _logger.LogError(
                ex,
                "Provider ID recovery failed for {FilePath}",
                primary.OriginalPath);
            StatusMessage = $"Provider ID preview failed: {ex.Message}";
            _notificationService?.ShowError(StatusMessage);
        }
        finally
        {
            EndProcessing();
        }
    }

    private bool CanChooseMatch(FileItemViewModel? row) =>
        row is not null &&
        !row.IsMatched &&
        !IsProcessing &&
        _previewService is IMatchSelectionPreviewService &&
        TryResolveRecoveryTarget(row, out var primary) &&
        primary.Candidates is { Count: > 0 };

    private bool CanResolveReviewedConflict(FileItemViewModel? row) =>
        row is not null &&
        row.CanResolveConflict &&
        !IsProcessing &&
        _approvedPlan is not null &&
        TryResolveRecoveryTarget(row, out var primary) &&
        primary.Identity is not null;

    private bool CanMatchByProviderId(FileItemViewModel? row) =>
        row is not null &&
        !IsProcessing &&
        TryResolveRecoveryTarget(row, out var primary) &&
        HasExactIdProvider(primary.MediaType);

    private bool CanRecoverPlanItem(FileOrganizationPlan plan, string originalPath)
    {
        if (_matchingPipeline is not IExactMatchingPipeline ||
            !TryResolveRecoveryTarget(plan, originalPath, out var primary))
        {
            return false;
        }

        return HasExactIdProvider(primary.MediaType);
    }

    private bool TryResolveRecoveryTarget(
        FileItemViewModel row,
        out FileOrganizationResult primary)
    {
        primary = null!;
        return _approvedPlan is not null &&
            TryResolveRecoveryTarget(_approvedPlan, row.FilePath, out primary);
    }

    private static bool TryResolveRecoveryTarget(
        FileOrganizationPlan plan,
        string originalPath,
        out FileOrganizationResult primary)
    {
        primary = null!;
        var comparer = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var paths = plan.Items.Select(item => item.OriginalPath).ToArray();
        var primaryPath = CompanionFileMatcher.FindOwningPrimary(originalPath, paths);
        if (string.IsNullOrWhiteSpace(primaryPath))
            return false;

        var target = plan.Items.FirstOrDefault(item =>
            string.Equals(
                Path.GetFullPath(item.OriginalPath),
                Path.GetFullPath(primaryPath),
                comparer));
        if (target is null)
            return false;

        primary = target;
        return true;
    }

    private static (
        FileOrganizationPlan Plan,
        IReadOnlySet<string> ResetPaths) ReplaceReviewedUnit(
            FileOrganizationPlan plan,
            FileOrganizationResult primary,
            FileOrganizationResult exactPreview)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var primaryPath = Path.GetFullPath(primary.OriginalPath);
        var resetPaths = plan.Items
            .Where(item =>
                primary.UnitId != Guid.Empty
                    ? item.UnitId == primary.UnitId
                    : comparer.Equals(
                          Path.GetFullPath(item.OriginalPath),
                          primaryPath) ||
                      comparer.Equals(
                          Path.GetFullPath(
                              CompanionFileMatcher.FindOwningPrimary(
                                  item.OriginalPath,
                                  new[] { primary.OriginalPath }) ??
                              string.Empty),
                          primaryPath))
            .Select(item => item.OriginalPath)
            .ToHashSet(comparer);
        var firstRemovedIndex = plan.Items
            .Select((item, index) => (item, index))
            .Where(entry => resetPaths.Contains(entry.item.OriginalPath))
            .Select(entry => entry.index)
            .DefaultIfEmpty(plan.Items.Count)
            .Min();
        var retained = plan.Items
            .Where(item => !resetPaths.Contains(item.OriginalPath))
            .ToList();
        retained.Insert(
            Math.Min(firstRemovedIndex, retained.Count),
            exactPreview);
        resetPaths.Add(exactPreview.OriginalPath);

        var expanded = CompanionPlanBuilder.Expand(
            plan with { Items = retained },
            includeSubtitles: true,
            includeSidecars: true);
        foreach (var item in expanded.Items)
        {
            if (item.UnitId != Guid.Empty &&
                (resetPaths.Contains(item.OriginalPath) ||
                 comparer.Equals(
                     Path.GetFullPath(
                         CompanionFileMatcher.FindOwningPrimary(
                             item.OriginalPath,
                             new[] { exactPreview.OriginalPath }) ??
                         string.Empty),
                     Path.GetFullPath(exactPreview.OriginalPath))))
            {
                resetPaths.Add(item.OriginalPath);
            }
        }

        return (expanded, resetPaths);
    }

    private void PublishInitialPreview(FileOrganizationPlan plan, PreviewConfiguration configuration)
    {
        _previewConfiguration = configuration;
        _approvedPlan = plan;
        RefreshPreviewRows(plan, resetPaths: null);
    }

    private void RefreshPreviewRows(
        FileOrganizationPlan plan,
        IReadOnlySet<string>? resetPaths)
    {
        // Only a new preview preselects safe units. Edits reset their affected paths
        // and preserve the user's choices everywhere else.
        var initialSelection = resetPaths is null ? GetSafeInitialSelectionPaths(plan) : null;
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var existing = MatchedFiles.ToDictionary(
            item => item.FilePath,
            comparer);
        var orderedRows = new List<FileItemViewModel>(plan.Items.Count);
        var comparisonTasks = new List<Task>();

        foreach (var preview in plan.Items)
        {
            var original = OriginalFiles.FirstOrDefault(file =>
                comparer.Equals(file.FilePath, preview.OriginalPath));
            if (!existing.TryGetValue(preview.OriginalPath, out var row))
                row = new FileItemViewModel();
            row.UpdateFromPreview(
                preview,
                original,
                CanRecoverPlanItem(plan, preview.OriginalPath),
                resetSelection: resetPaths?.Contains(preview.OriginalPath) == true,
                action: plan.Action);
            if (initialSelection is not null)
                row.IsSelected = initialSelection.Contains(preview.OriginalPath);
            orderedRows.Add(row);
            if (row.IsConflict && row.TryBeginConflictComparison())
            {
                comparisonTasks.Add(PopulateConflictComparisonAsync(
                    row,
                    preview.OriginalPath,
                    preview.NewPath,
                    row.ConflictComparisonKey!));
            }
        }

        for (var index = 0; index < orderedRows.Count; index++)
        {
            var desired = orderedRows[index];
            if (index < MatchedFiles.Count &&
                ReferenceEquals(MatchedFiles[index], desired))
            {
                continue;
            }

            var currentIndex = MatchedFiles.IndexOf(desired);
            if (currentIndex >= 0)
                MatchedFiles.Move(currentIndex, index);
            else
                MatchedFiles.Insert(index, desired);
        }

        while (MatchedFiles.Count > orderedRows.Count)
            MatchedFiles.RemoveAt(MatchedFiles.Count - 1);

        TrackConflictComparisonTasks(comparisonTasks);
    }

    /// <summary>Waits for currently queued conflict comparison metadata.</summary>
    public Task WaitForConflictComparisonsAsync() =>
        Task.WhenAll(GetPendingConflictComparisonTasks());

    private async Task PopulateConflictComparisonAsync(
        FileItemViewModel row,
        string incomingPath,
        string? existingPath,
        string comparisonKey)
    {
        var destinationExists = await Task.Run(() => File.Exists(existingPath));
        var incomingSummary = await BuildFileSummaryAsync(incomingPath);
        var existingSummary = await BuildFileSummaryAsync(existingPath);
        await EnqueueAndWaitAsync(() =>
        {
            row.TryCompleteConflictComparison(
                comparisonKey,
                destinationExists,
                incomingSummary,
                existingSummary);
        });
    }

    private void TrackConflictComparisonTasks(IReadOnlyList<Task> tasks)
    {
        if (tasks.Count == 0)
            return;

        lock (_conflictComparisonTaskGate)
        {
            foreach (var task in tasks)
                _conflictComparisonTasks.Add(task);
        }

        _ = Task.WhenAll(tasks).ContinueWith(
            _ =>
            {
                lock (_conflictComparisonTaskGate)
                {
                    foreach (var task in tasks)
                        _conflictComparisonTasks.Remove(task);
                }

                Enqueue(NotifyReviewStateChanged);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private Task[] GetPendingConflictComparisonTasks()
    {
        lock (_conflictComparisonTaskGate)
            return [.. _conflictComparisonTasks];
    }

    private async Task<string> BuildFileSummaryAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "Size unavailable · Resolution unavailable";

        string size;
        try
        {
            size = await Task.Run(() =>
            {
                var file = new FileInfo(path);
                return file.Exists
                    ? FileItemViewModel.FormatFileSize(file.Length)
                    : "Size unavailable";
            });
        }
        catch (Exception ex) when (ex is
            IOException or
            UnauthorizedAccessException or
            ArgumentException or
            NotSupportedException)
        {
            size = "Size unavailable";
        }

        var resolution = "Resolution unavailable";
        if (_mediaInfoService is not null &&
            !string.Equals(size, "Size unavailable", StringComparison.Ordinal))
        {
            try
            {
                var media = await _mediaInfoService.GetMediaInfoAsync(path);
                var video = media?.VideoStreams.FirstOrDefault();
                if (video is not null &&
                    video.TryGetValue("Width", out var width) &&
                    video.TryGetValue("Height", out var height) &&
                    int.TryParse(width, out var parsedWidth) &&
                    int.TryParse(height, out var parsedHeight) &&
                    parsedWidth > 0 &&
                    parsedHeight > 0)
                {
                    resolution = $"{parsedWidth} × {parsedHeight}";
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(
                    ex,
                    "Could not load resolution for conflict comparison: {Path}",
                    path);
            }
        }

        return $"{size} · {resolution}";
    }

    /// <summary>Replaces one reviewed destination safely and resets approval for its full unit.</summary>
    public bool UpdateReviewedDestination(
        FileItemViewModel row,
        string fileName,
        string folder)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_approvedPlan is null ||
            !TryResolveRecoveryTarget(row, out var primary) ||
            primary.Identity is null)
        {
            return false;
        }

        var validationError = GetDestinationFileNameValidationError(
            row,
            fileName,
            folder);
        if (!string.IsNullOrWhiteSpace(validationError))
        {
            var failed = MarkUnitFailed(
                _approvedPlan,
                primary,
                validationError);
            _approvedPlan = failed;
            RefreshPreviewRows(failed, UnitPaths(failed, primary));
            StatusMessage = validationError;
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return false;
        }

        var replacement = primary with
        {
            NewPath = Path.Combine(folder, fileName),
            Success = true,
            Warnings = RemoveSafetyWarnings(primary.Warnings),
            ConflictResolution = ConflictResolution.Ask,
            ExistingDestinationSha256 = null,
            ReviewedSourceSha256 = null
        };
        var (updatedPlan, resetPaths) = ReplaceReviewedUnit(
            _approvedPlan,
            primary,
            replacement);
        var validated = ValidatePlanSafety(updatedPlan);
        _approvedPlan = validated.Plan;
        RefreshPreviewRows(validated.Plan, resetPaths);
        var updatedUnit = UnitItems(validated.Plan, replacement).ToList();
        if (updatedUnit.Any(item => !item.Success))
        {
            StatusMessage =
                $"Destination needs review: {updatedUnit.SelectMany(item => item.Warnings).FirstOrDefault() ?? "Resolve the conflict."}";
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return false;
        }

        StatusMessage = "Destination updated. Review the full affected unit before applying.";
        _notificationService?.ShowInfo(StatusMessage);
        NotifyReviewStateChanged();
        return true;
    }

    /// <summary>Validates a live destination edit against illegal names and actual plan/disk collisions.</summary>
    public string GetDestinationFileNameValidationError(
        FileItemViewModel row,
        string fileName,
        string? folder = null)
    {
        if (_approvedPlan is null ||
            !TryResolveRecoveryTarget(row, out var primary))
        {
            return "This reviewed destination is no longer available.";
        }

        return DestinationFileNameValidator.Validate(
            _approvedPlan,
            primary,
            fileName,
            folder ?? row.PreviewDestinationFolder);
    }

    private static FileOrganizationPlan MarkUnitSkipped(
        FileOrganizationPlan plan,
        FileOrganizationResult primary) =>
        plan with
        {
            Items = plan.Items
                .Select(item => IsSameUnit(plan, item, primary)
                    ? item with
                    {
                        Warnings = item.Warnings.Append("Skipped by user").ToArray(),
                        Success = false
                    }
                    : item)
                .ToList()
        };

    private static FileOrganizationPlan MarkUnitFailed(
        FileOrganizationPlan plan,
        FileOrganizationResult primary,
        string warning) =>
        plan with
        {
            Items = plan.Items
                .Select(item => IsSameUnit(plan, item, primary)
                    ? item with
                    {
                        Warnings = item.Warnings.Append(warning).ToArray(),
                        Success = false
                    }
                    : item)
                .ToList()
        };

    private static IReadOnlySet<string> UnitPaths(
        FileOrganizationPlan plan,
        FileOrganizationResult primary)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        return UnitItems(plan, primary)
            .Select(item => item.OriginalPath)
            .ToHashSet(comparer);
    }

    private static IEnumerable<FileOrganizationResult> UnitItems(
        FileOrganizationPlan plan,
        FileOrganizationResult primary) =>
        plan.Items.Where(item => IsSameUnit(plan, item, primary));

    private static bool IsSameUnit(
        FileOrganizationPlan plan,
        FileOrganizationResult left,
        FileOrganizationResult right)
    {
        if (left.UnitId != Guid.Empty && left.UnitId == right.UnitId)
            return true;

        var paths = plan.Items.Select(item => item.OriginalPath).ToArray();
        var leftPrimary = CompanionFileMatcher.FindOwningPrimary(left.OriginalPath, paths);
        var rightPrimary = CompanionFileMatcher.FindOwningPrimary(right.OriginalPath, paths);
        var comparer = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            leftPrimary ?? left.OriginalPath,
            rightPrimary ?? right.OriginalPath,
            comparer);
    }

    private static IReadOnlyList<string> RemoveSafetyWarnings(
        IReadOnlyList<string> warnings) =>
        warnings
            .Where(warning =>
                !warning.Contains("Destination", StringComparison.OrdinalIgnoreCase) &&
                !warning.Contains("conflict", StringComparison.OrdinalIgnoreCase) &&
                !warning.Contains("preflight", StringComparison.OrdinalIgnoreCase) &&
                !warning.Contains("already exists", StringComparison.OrdinalIgnoreCase))
            .ToList();

    private static (FileOrganizationPlan Plan, bool Changed) ValidatePlanSafety(
        FileOrganizationPlan plan)
    {
        var errors = new Dictionary<string, string>(
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        var ready = plan.Items
            .Where(item =>
                item.Success &&
                item.Identity is not null &&
                !string.IsNullOrWhiteSpace(item.NewPath))
            .ToList();

        foreach (var item in ready)
        {
            if (!File.Exists(item.OriginalPath))
                errors[item.OriginalPath] = $"Reviewed source is missing: {item.OriginalPath}";
            else if (item.ConflictResolution == ConflictResolution.Replace &&
                (string.IsNullOrWhiteSpace(item.ExistingDestinationSha256) ||
                 string.IsNullOrWhiteSpace(item.ReviewedSourceSha256) ||
                 !File.Exists(item.NewPath)))
                errors[item.OriginalPath] =
                    $"Reviewed replacement destination is missing or lacks safety evidence: {item.NewPath}";
            else if (!TryValidateDestination(
                plan.OutputRoot,
                item.NewPath!,
                out var error))
                errors[item.OriginalPath] = error;
            else if (Directory.Exists(item.NewPath!))
                errors[item.OriginalPath] =
                    $"Destination is a directory: {item.NewPath}";
            else if (plan.Items.Any(other =>
                !ReferenceEquals(other, item) &&
                PathsReferToSameLocation(
                    other.OriginalPath,
                    item.NewPath!)))
                errors[item.OriginalPath] =
                    $"Destination conflicts with another source: {item.NewPath}";
            else if (File.Exists(item.NewPath) &&
                !PathsReferToSameLocation(
                    item.OriginalPath,
                    item.NewPath!) &&
                item.ConflictResolution != ConflictResolution.Replace)
                errors[item.OriginalPath] =
                    $"Destination already exists: {item.NewPath}";
        }

        for (var index = 0; index < ready.Count; index++)
        {
            for (var otherIndex = index + 1; otherIndex < ready.Count; otherIndex++)
            {
                if (PathsReferToSameLocation(
                    ready[index].NewPath!,
                    ready[otherIndex].NewPath!))
                {
                    errors[ready[index].OriginalPath] =
                        $"Destination conflicts with another reviewed row: {ready[index].NewPath}";
                    errors[ready[otherIndex].OriginalPath] =
                        $"Destination conflicts with another reviewed row: {ready[otherIndex].NewPath}";
                }
            }
        }

        if (errors.Count == 0)
            return (plan, false);

        var failedUnits = plan.Items
            .Where(item => errors.ContainsKey(item.OriginalPath))
            .SelectMany(item => errors.Keys
                .Select(errorPath => plan.Items.First(candidate =>
                    string.Equals(
                        candidate.OriginalPath,
                        errorPath,
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal)))
                .Where(errorItem => IsSameUnit(plan, item, errorItem)))
            .Select(item => item.UnitId)
            .ToHashSet();
        var failedPaths = new HashSet<string>(
            plan.Items
                .Where(item =>
                    errors.ContainsKey(item.OriginalPath) ||
                    item.UnitId != Guid.Empty && failedUnits.Contains(item.UnitId))
                .Select(item => item.OriginalPath),
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        var validated = plan.Items
            .Select(item =>
            {
                if (!failedPaths.Contains(item.OriginalPath))
                    return item;

                var warning = errors.TryGetValue(item.OriginalPath, out var direct)
                    ? direct
                    : errors
                        .Where(entry => plan.Items.Any(candidate =>
                            string.Equals(
                                candidate.OriginalPath,
                                entry.Key,
                                OperatingSystem.IsWindows()
                                    ? StringComparison.OrdinalIgnoreCase
                                    : StringComparison.Ordinal) &&
                            IsSameUnit(plan, item, candidate)))
                        .Select(entry => entry.Value)
                        .FirstOrDefault()
                        ?? "The reviewed unit has a destination conflict.";
                return item with
                {
                    Warnings = item.Warnings.Contains(warning)
                        ? item.Warnings
                        : item.Warnings.Append(warning).ToArray(),
                    Success = false
                };
            })
            .ToList();
        return (plan with { Items = validated }, true);
    }

    private static bool IsSkipped(FileOrganizationResult item) =>
        item.Warnings.Any(warning =>
            warning.Contains("skipped by user", StringComparison.OrdinalIgnoreCase));

    private static bool TryValidateDestination(
        string outputRoot,
        string destination,
        out string error)
    {
        if (!Path.IsPathFullyQualified(outputRoot) ||
            !Path.IsPathFullyQualified(destination))
        {
            error = "Destination paths must be absolute.";
            return false;
        }

        if (!IsAtOrBelow(Path.GetFullPath(outputRoot), Path.GetFullPath(destination)))
        {
            error = $"Destination is outside the reviewed output root: {destination}";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool IsAtOrBelow(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) &&
            (relative == "." ||
             (!relative.Equals("..", StringComparison.Ordinal) &&
              !relative.StartsWith(
                  $"..{Path.DirectorySeparatorChar}",
                  OperatingSystem.IsWindows()
                      ? StringComparison.OrdinalIgnoreCase
                      : StringComparison.Ordinal)));
    }

    private static bool PathsReferToSameLocation(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    private void PublishPlanOutcome(
        FileOrganizationPlan plan,
        string contextualMessage)
    {
        var validCount = plan.Items.Count(item =>
            item.Success &&
            item.Identity is not null &&
            !FileOrganizationNoOp.IsSameFileDestination(item, plan.Action) &&
            !FileOrganizationNoOp.HasAlreadyOrganizedMessage(item));
        var reviewCount = plan.Items.Count(item =>
            !item.Success && !IsSkipped(item));
        if (validCount == 0 && reviewCount > 0)
            _notificationService?.ShowError(contextualMessage);
        else if (reviewCount > 0)
            _notificationService?.ShowWarning(contextualMessage);
        else if (validCount > 0)
            _notificationService?.ShowSuccess(contextualMessage);
        else
            _notificationService?.ShowInfo(contextualMessage);
    }

    [RelayCommand]
    private async Task MatchWithDatasourceAsync(string? datasource)
    {
        if (IsProcessing)
            return;

        var originalDatasource = datasource ?? "auto";
        var menuItem = _datasourceCatalog.Get(originalDatasource);
        if (menuItem.SelectionValue != "auto" && !menuItem.IsConfigured)
        {
            StatusMessage = menuItem.Text;
            _notificationService?.ShowWarning(StatusMessage);
            if (menuItem.SettingsSection is not null)
                _navigationService?.NavigateTo("settings", menuItem.SettingsSection);
            return;
        }

        var normalizedDatasource = NormalizeDatasource(originalDatasource);
        PresetDatasourceWarning = string.Empty;
        if (!IsSupportedDatasource(originalDatasource))
        {
            PresetDatasourceWarning =
                $"The datasource '{originalDatasource}' is no longer available. Auto is selected instead.";
            StatusMessage = PresetDatasourceWarning;
            _logger.LogWarning(
                "Datasource {Datasource} is unavailable; selecting automatic matching",
                originalDatasource);
            _notificationService?.ShowWarning(PresetDatasourceWarning);
        }
        else
        {
            _notificationService?.Clear();
        }

        var changed = !string.Equals(
            ActiveDatasource,
            normalizedDatasource,
            StringComparison.OrdinalIgnoreCase);
        if (changed)
        {
            ActiveDatasource = normalizedDatasource;
            InvalidateApprovedPlan();
            MatchedFiles.Clear();
        }
        var (category, label) = CategorizeDatasource(normalizedDatasource);
        ActiveMatchMode = category;
        ActiveDatasourceLabel = label;

        if (changed &&
            AutoMatchOnDatasourceSwitch &&
            CanMatchFiles)
        {
            await MatchWithDatasourceOverrideAsync(normalizedDatasource);
            return;
        }

        if (string.IsNullOrEmpty(PresetDatasourceWarning))
        {
            StatusMessage = changed
                ? $"Datasource: {label}. Choose Match to create an apply-ready preview."
                : $"Datasource remains: {label}.";
        }
    }

#if !MEDIAMATH_TESTS
    /// <summary>
    /// Opens the standalone expression sandbox and optionally saves to Settings.
    /// </summary>
    [RelayCommand]
    private Task EditFormatAsync() =>
        EditFormatCoreAsync(invokingFilePath: null);

    internal async Task EditFormatCoreAsync(string? invokingFilePath)
    {
        if (ShellIsBusy)
        {
            StatusMessage = "Wait for the current operation to finish before editing a format.";
            _notificationService?.ShowWarning(StatusMessage);
            return;
        }

        try
        {
            var expressionEngine = App.GetService<Core.Expressions.IExpressionEngine>();
            var dialog = new ExpressionEditorDialog(expressionEngine, SelectedPreset?.RenamePattern, invokingFilePath: invokingFilePath);
            var result = await GetDialogService().ShowAsync(dialog);
            if (result != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
                return;

            if (_settingsRepository is null)
            {
                StatusMessage = "The expression was not saved because settings storage is unavailable.";
                _notificationService?.ShowError(StatusMessage);
                return;
            }

            await _settingsRepository.UpdateAsync(
                settings => dialog.ViewModel.SaveToSettings(settings.RenamePatterns));
            InvalidateApprovedPlan();
            StatusMessage =
                $"Saved expression to Settings > Patterns > {dialog.ViewModel.SaveTarget}.";
            _notificationService?.ShowSuccess(StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = "The expression sandbox could not be completed. Try again.";
            _notificationService?.ShowError(StatusMessage);
            _logger.LogWarning(ex, "Failed to complete expression sandbox");
        }
    }

    [RelayCommand]
    private void OpenPreferences()
    {
        // Navigate to Settings page
        if (App.MainWindow.Content is Microsoft.UI.Xaml.Controls.Grid rootGrid)
        {
            var navView = rootGrid.Children.OfType<Microsoft.UI.Xaml.Controls.NavigationView>().FirstOrDefault();
            if (navView is not null)
            {
                navView.SelectedItem = navView.SettingsItem;
            }
        }
    }
#endif

    [RelayCommand(CanExecute = nameof(CanApplyRenames))]
    private Task RenameAsync() =>
        ExecuteApprovedPlanAsync(testPlan: false);

    [RelayCommand(CanExecute = nameof(CanApplyRenames))]
    private Task TestPlanAsync() =>
        ExecuteApprovedPlanAsync(testPlan: true);

    private IEnumerable<string> GetSelectedReviewedPaths() =>
        MatchedFiles.Where(file => file.IsSelected && file.IsReadyPreview)
            .Select(file => file.FilePath);

    private async Task ExecuteApprovedPlanAsync(bool testPlan)
    {
        if (!CanApplyRenames || _approvedPlan is not { } plan) return;
        var workflowVersion = Interlocked.Read(ref _workflowVersion);

        if (_batchService is null)
        {
            StatusMessage = "Batch service not available.";
            return;
        }

        var selectedPaths = GetSelectedReviewedPaths().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedUnitPaths = CompanionPlanBuilder.SelectUnits(
                plan.Items,
                selectedPaths)
            .Select(item => item.OriginalPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var validation = ValidatePlanSafety(plan);
        if (validation.Changed)
        {
            _approvedPlan = validation.Plan;
            RefreshPreviewRows(validation.Plan, selectedUnitPaths);
        }

        var selectedBeforeApply = CompanionPlanBuilder.SelectUnits(
            validation.Plan.Items,
            selectedPaths);
        if (selectedBeforeApply.Any(item =>
                !item.Success || string.IsNullOrWhiteSpace(item.NewPath)))
        {
            StatusMessage = (testPlan ? "Test Plan" : "Apply") +
                " blocked. A selected destination changed or the reviewed unit has a conflict; no files were changed.";
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return;
        }

        var replacementCount = selectedBeforeApply.Count(item =>
            item.ConflictResolution == ConflictResolution.Replace);
        if (!testPlan && replacementCount > 0)
        {
            var confirmed = ConfirmReplaceOverride is not null
                ? await ConfirmReplaceOverride(replacementCount)
                : await _confirmReplace(replacementCount);
            // The dialog confirms this selection, not just the plan or the number of replacements.
            if (!IsCurrentPlan(workflowVersion, validation.Plan) ||
                !CanApplyRenames ||
                !selectedPaths.SetEquals(GetSelectedReviewedPaths()))
            {
                return;
            }
            if (!confirmed)
            {
                StatusMessage =
                    "Replace cancelled. No files were changed and the reviewed plan remains available.";
                _notificationService?.ShowInfo(StatusMessage);
                return;
            }
        }

        BeginProcessing();
        BatchProgress.IsRunning = true;
        _batchCts = new CancellationTokenSource();

        var approvedPlan = validation.Plan with
        {
            Action = testPlan ? RenameAction.Test : validation.Plan.Action,
            Items = selectedBeforeApply
        };

        var progressGate = new object();
        var acceptsProgress = true;
        var progress = new Progress<BatchProgress>(p =>
        {
            Enqueue(() =>
            {
                lock (progressGate)
                {
                    if (!acceptsProgress) return;
                    BatchProgress.Update(p.TotalFiles, p.CompletedFiles, p.FailedFiles, p.CurrentFile);
                    var operation = testPlan ? "Testing plan" : "Renaming";
                    StatusMessage = $"{operation}: {p.CompletedFiles + p.FailedFiles}/{p.TotalFiles}...";
                }
            });
        });

        var completedApplication = false;
        var failedApplication = false;
        try
        {
            BatchJob job;
            try
            {
                job = await _batchService.ExecuteAsync(approvedPlan, progress, _batchCts.Token);
            }
            finally
            {
                // Reports already queued by Progress<T> must not replace terminal state.
                lock (progressGate)
                    acceptsProgress = false;
            }
            BatchProgress.Update(approvedPlan.Items.Count, job.CompletedCount, job.FailedCount, null);
            var canTrustCompletedItems =
                approvedPlan.Action != RenameAction.Test &&
                job.CompletedCount > 0 &&
                (job.Status == BatchStatus.Cancelled ||
                 job.Status == BatchStatus.Completed && job.FailedCount == 0);
            var successfulResults = job.Files
                .Where(file =>
                    file.Status == BatchFileStatus.Success &&
                    !string.IsNullOrWhiteSpace(file.NewPath))
                .ToList();
            completedApplication = canTrustCompletedItems;
            failedApplication =
                job.Status == BatchStatus.Failed ||
                job.FailedCount > 0;

            if (_undoService is not null)
            {
                if (canTrustCompletedItems)
                {
                    var undoEntries = successfulResults
                        .Select(f => new UndoEntry(
                            f.FilePath,
                            f.NewPath!,
                            DateTimeOffset.UtcNow,
                            GetMediaType(approvedPlan, f.FilePath),
                            Action: approvedPlan.Action))
                        .ToList();

                    if (undoEntries.Count > 0)
                        await _undoService.RecordAsync(undoEntries, approvedPlan.Id, CancellationToken.None);
                }
            }

            foreach (var result in job.Files)
            {
                var previewItem = MatchedFiles.FirstOrDefault(file =>
                    string.Equals(file.FilePath, result.FilePath, StringComparison.OrdinalIgnoreCase));
                if (previewItem is null) continue;

                if (!testPlan && result.Status != BatchFileStatus.Skipped)
                    previewItem.IsSelected = false;
                if (result.Status == BatchFileStatus.Skipped &&
                    string.Equals(
                        result.Error,
                        FileOrganizationNoOp.Message,
                        StringComparison.Ordinal))
                {
                    previewItem.MarkAlreadyOrganized(FileOrganizationNoOp.Message);
                }
                previewItem.PreviewWarning = result.Status == BatchFileStatus.Success
                    ? string.Empty
                    : previewItem.IsAlreadyOrganized
                        ? previewItem.PreviewWarning
                        : result.Error ?? (testPlan ? "Not validated." : "Not applied.");
                if (canTrustCompletedItems &&
                    result.Status == BatchFileStatus.Success &&
                    !string.IsNullOrWhiteSpace(result.NewPath))
                {
                    previewItem.MarkCompleted(
                        result.NewPath!,
                        approvedPlan.Action,
                        moveSource: false);
                    var sourceItem = OriginalFiles.FirstOrDefault(file =>
                        string.Equals(
                            file.FilePath,
                            result.FilePath,
                            StringComparison.OrdinalIgnoreCase));
                    if (approvedPlan.Action == RenameAction.Move && sourceItem is not null)
                    {
                        sourceItem.MarkCompleted(
                            result.NewPath!,
                            approvedPlan.Action,
                            moveSource: true);
                    }
                }
            }

            if (canTrustCompletedItems && successfulResults.Count > 0)
            {
                SetCompletedBatch(
                    approvedPlan.Id,
                    approvedPlan.OutputRoot,
                    successfulResults.Count,
                    _undoService is not null);
                PreserveSourceSelectionIntent();
            }

            if (job.Status == BatchStatus.Failed || job.FailedCount > 0)
            {
                var failedPaths = job.Files
                    .Where(file => file.Status == BatchFileStatus.Failed)
                    .Select(file => file.FilePath)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                MarkPlanRowsFailed(
                    approvedPlan,
                    failedPaths,
                    job.Files
                        .FirstOrDefault(file => failedPaths.Contains(file.FilePath))
                        ?.Error ?? (testPlan ? "The reviewed unit could not be validated." : "The reviewed unit could not be applied."));
            }

            if (approvedPlan.Action == RenameAction.Test)
            {
                StatusMessage = job.Status switch
                {
                    BatchStatus.Completed => HomeWorkflowState.FormatTestPlanResult(job.CompletedCount, job.FailedCount),
                    BatchStatus.Cancelled => $"Test Plan cancelled — {job.CompletedCount} checked; no files changed.",
                    _ => "Test Plan failed; no files changed."
                };
                if (job.Status == BatchStatus.Cancelled)
                    _notificationService?.ShowInfo(StatusMessage);
                else if (job.Status == BatchStatus.Completed && job.FailedCount == 0)
                    _notificationService?.ShowSuccess(StatusMessage);
                else
                    _notificationService?.ShowError(StatusMessage);
                return;
            }

            StatusMessage = job.Status switch
            {
                BatchStatus.Completed when
                    job.CompletedCount == 0 &&
                    job.FailedCount == 0 &&
                    job.Files.All(file => file.Status == BatchFileStatus.Skipped) =>
                    FileOrganizationNoOp.Message,
                BatchStatus.Completed => $"Done — {job.CompletedCount} applied, {job.FailedCount} failed.",
                BatchStatus.Cancelled => $"Cancelled — {job.CompletedCount} applied before cancellation.",
                BatchStatus.Failed => "Batch operation failed.",
                _ => "Operation completed."
            };

            if (job.Status == BatchStatus.Completed &&
                job.CompletedCount == 0 &&
                job.FailedCount == 0 &&
                job.Files.All(file => file.Status == BatchFileStatus.Skipped))
                _notificationService?.ShowInfo(FileOrganizationNoOp.Message);
            else if (job.Status == BatchStatus.Completed && job.FailedCount == 0)
                _notificationService?.ShowSuccess($"Batch complete — {job.CompletedCount} file(s) applied.");
            else if (job.Status == BatchStatus.Completed && job.FailedCount > 0)
                _notificationService?.ShowError($"Batch finished with {job.FailedCount} error(s).");
            else if (job.Status == BatchStatus.Cancelled)
                _notificationService?.ShowInfo($"Batch cancelled — {job.CompletedCount} renamed before stop.");
            else if (job.Status == BatchStatus.Failed)
                _notificationService?.ShowError("Batch failed. The selected reviewed unit was not applied.");
        }
        catch (Exception ex)
        {
            failedApplication = true;
            MarkPlanRowsFailed(
                approvedPlan,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                ex.Message);
            _logger.LogError(ex, "Batch {Action} failed", approvedPlan.Action);
            StatusMessage = testPlan ? $"Test Plan failed; no files changed. {ex.Message}" : $"Rename error: {ex.Message}";
            _notificationService?.ShowError(StatusMessage);
        }
        finally
        {
            BatchProgress.IsRunning = false;
            _batchCts?.Dispose();
            _batchCts = null;
            if (testPlan && !failedApplication)
            {
                NotifyReviewStateChanged();
            }
            else
            {
                InvalidateApprovedPlan(
                    preserveCompletedApplication: completedApplication,
                    failedAction: failedApplication ? approvedPlan.Action : null);
            }
            EndProcessing();
        }
    }

    private void MarkPlanRowsFailed(
        FileOrganizationPlan plan,
        IReadOnlySet<string> failedPaths,
        string error)
    {
        var failedItems = plan.Items
            .Where(item =>
                failedPaths.Count == 0 ||
                failedPaths.Contains(item.OriginalPath))
            .ToList();
        foreach (var row in MatchedFiles)
        {
            var planItem = plan.Items.FirstOrDefault(item =>
                string.Equals(
                    item.OriginalPath,
                    row.FilePath,
                    StringComparison.OrdinalIgnoreCase));
            if (planItem is null ||
                !failedItems.Any(failed =>
                    IsSameUnit(plan, planItem, failed)))
            {
                continue;
            }

            row.UpdateFromPreview(
                planItem with
                {
                    Success = false,
                    Warnings = planItem.Warnings.Append(error).ToArray()
                },
                OriginalFiles.FirstOrDefault(source =>
                    string.Equals(
                        source.FilePath,
                        row.FilePath,
                        StringComparison.OrdinalIgnoreCase)),
                row.CanMatchByProviderId,
                resetSelection: true,
                action: plan.Action);
        }
    }

    /// <summary>Alias for backward compatibility with existing tests and XAML.</summary>
    [RelayCommand]
    private Task ApplyRenamesAsync() => RenameAsync();

    [RelayCommand]
    private void CancelBatch()
    {
        _batchCts?.Cancel();
        StatusMessage = "Cancelling...";
    }

    [RelayCommand(CanExecute = nameof(CanUndoLast))]
    private async Task UndoLastAsync()
    {
        if (_undoService is null || _completedBatchId is null)
        {
            StatusMessage = "Nothing from the current completed batch can be reverted.";
            return;
        }

        var completedBatchId = _completedBatchId.Value;
        HistorySessionViewModel? session;
        try
        {
            session = await GetUndoSessionAsync(completedBatchId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Revert failed");
            StatusMessage = $"Revert error: {ex.Message}";
            CanUndo = false;
            return;
        }

        if (session is null)
        {
            StatusMessage = "The completed batch is no longer safely revertible.";
            CanUndo = false;
            return;
        }

        if (!await (ConfirmUndoSessionOverride ?? _confirmUndoSession)(session))
            return;

        BeginProcessing();
        try
        {
            var result = await _undoService.UndoSessionAsync(completedBatchId);
            LastUndoResults.Clear();
            foreach (var entry in result.Entries)
            {
                LastUndoResults.Add(
                    $"{Path.GetFileName(entry.NewPath)}: {(entry.Success ? "Reverted" : "Not undone")} — {entry.Reason}");
            }

            foreach (var entry in result.Entries.Where(entry => entry.Success))
                RestoreCompletedRows(entry.OriginalPath, entry.NewPath);
            if (result.SucceededCount > 0)
                PreserveSourceSelectionIntent();

            StatusMessage = result.NotUndoneCount == 0
                ? $"Reverted {result.SucceededCount} file{(result.SucceededCount == 1 ? string.Empty : "s")}."
                : $"Reverted {result.SucceededCount} file{(result.SucceededCount == 1 ? string.Empty : "s")}; {result.NotUndoneCount} not undone.";
            if (result.NotUndoneCount == 0)
                _notificationService?.ShowSuccess(StatusMessage);
            else
                _notificationService?.ShowWarning(StatusMessage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Revert failed");
            StatusMessage = $"Revert error: {ex.Message}";
        }
        finally
        {
            EndProcessing();
            await RefreshCanUndoAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenCompletedFolder))]
    private async Task OpenCompletedFolderAsync()
    {
        if (!CanOpenCompletedFolder)
            return;

        var outputRoot = _completedOutputRoot;
        try
        {
            var opened = FolderOpener is not null
                ? await FolderOpener(outputRoot)
#if MEDIAMATH_TESTS
                : false;
#else
                : await OpenFolderAsync(outputRoot);
#endif
            if (!opened)
                throw new IOException("Windows could not open the completed output folder.");
            StatusMessage = $"Opened completed output folder: {outputRoot}";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open completed output folder {OutputRoot}", outputRoot);
            StatusMessage = $"Open folder error: {ex.Message}";
            _notificationService?.ShowError(StatusMessage);
        }
    }

#if !MEDIAMATH_TESTS
    private static async Task<bool> OpenFolderAsync(string folderPath)
    {
        var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folderPath);
        return await Windows.System.Launcher.LaunchFolderAsync(folder);
    }
#endif

    [RelayCommand(CanExecute = nameof(CanClearCompleted))]
    private void ClearCompleted()
    {
        foreach (var row in MatchedFiles.Where(row => row.IsCompleted).ToList())
            MatchedFiles.Remove(row);
        foreach (var source in OriginalFiles
            .Where(row =>
                row.IsCompleted &&
                row.AppliedAction == RenameAction.Move)
            .ToList())
        {
            OriginalFiles.Remove(source);
        }

        ResetCompletedBatch();
        StatusMessage = "Completed items cleared.";
        _notificationService?.Clear();
        NotifyReviewStateChanged();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (string.IsNullOrEmpty(SelectedFolder)) return;

        BeginProcessing(scanning: true);
        // An empty (or failed) scan never reaches AddFiles' invalidation path.
        InvalidateApprovedPlan();
        OriginalFiles.Clear();
        MatchedFiles.Clear();
        ResetSourceSelectionIntent();
        StatusMessage = "Refreshing...";

        try
        {
            await ScanFolderAsync(SelectedFolder);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Refresh failed");
            StatusMessage = $"Refresh error: {ex.Message}";
        }
        finally
        {
            UpdateStatusMessage();
            EndProcessing(scanning: true);
        }
    }

    [RelayCommand]
    private void SortOriginalFiles()
    {
        var sorted = OriginalFiles.OrderBy(f => f.OriginalFileName).ToList();
        OriginalFiles.Clear();
        foreach (var file in sorted)
        {
            OriginalFiles.Add(file);
        }
    }

    [RelayCommand]
    private void SortMatchedFiles()
    {
        if (MatchedFiles.Count == 0)
            return;

        var sortedRows = MatchedFiles
            .OrderBy(file => file.NewFileName, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.RowId)
            .ToArray();
        var rank = sortedRows
            .Select((rowId, index) => (rowId, index))
            .ToDictionary(entry => entry.rowId, entry => entry.index);
        var sorted = OriginalFiles
            .OrderBy(file => rank.TryGetValue(file.RowId, out var index) ? index : int.MaxValue)
            .ThenBy(file => file.OriginalFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        OriginalFiles.Clear();
        foreach (var file in sorted)
            OriginalFiles.Add(file);
    }

    private void SyncPairedReviewRows()
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var reviews = MatchedFiles.ToDictionary(file => file.RowId);
        AssociateImportedReviewRows(reviews, comparer, OriginalFiles);
        var pairedRowIds = new HashSet<Guid>();
        var desired = new List<(string Key, FileItemViewModel? Source, FileItemViewModel? Review)>();

        foreach (var source in OriginalFiles)
        {
            var key = source.RowKey;
            pairedRowIds.Add(source.RowId);
            desired.Add((
                key,
                source,
                reviews.GetValueOrDefault(source.RowId)));
        }

        foreach (var review in MatchedFiles)
        {
            if (pairedRowIds.Add(review.RowId))
                desired.Add((review.RowKey, null, review));
        }

        var existing = PairedReviewRows.ToDictionary(
            row => row.Key,
            StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < desired.Count; index++)
        {
            var item = desired[index];
            if (!existing.TryGetValue(item.Key, out var paired))
            {
                paired = new PairedReviewItemViewModel(item.Source, item.Review, ReviewLayout);
                existing[item.Key] = paired;
            }
            else
            {
                paired.Update(item.Source, item.Review);
            }

            if (index < PairedReviewRows.Count && ReferenceEquals(PairedReviewRows[index], paired))
                continue;
            var currentIndex = PairedReviewRows.IndexOf(paired);
            if (currentIndex < 0)
                PairedReviewRows.Insert(index, paired);
            else if (currentIndex != index)
                PairedReviewRows.Move(currentIndex, index);
        }

        while (PairedReviewRows.Count > desired.Count)
        {
            var removed = PairedReviewRows[^1];
            PairedReviewRows.RemoveAt(PairedReviewRows.Count - 1);
            removed.Update(null, null);
        }

        // Re-evaluate surviving pairs too: adding/removing a namesake changes their labels.
        var duplicateNames = PairedReviewRows
            .CountBy(pair => pair.CurrentFileName, comparer)
            .Where(entry => entry.Value > 1)
            .Select(entry => entry.Key)
            .ToHashSet(comparer);
        foreach (var pair in PairedReviewRows)
            pair.HasDuplicateSourceName = duplicateNames.Contains(pair.CurrentFileName);
    }

    private static void AssociateImportedReviewRows(
        IDictionary<Guid, FileItemViewModel> reviewsById,
        StringComparer pathComparer,
        IReadOnlyCollection<FileItemViewModel> sourceRows)
    {
        var sourcesById = sourceRows.ToDictionary(source => source.RowId);
        foreach (var review in reviewsById.Values
                     .Where(review => !sourcesById.ContainsKey(review.RowId))
                     .ToList())
        {
            var matchingSources = sourceRows
                .Where(source => pathComparer.Equals(
                    source.FilePath,
                    review.ReviewSourcePath))
                .Take(2)
                .ToList();
            if (matchingSources.Count != 1)
                continue;

            reviewsById.Remove(review.RowId);
            review.AdoptRowIdentity(matchingSources[0]);
            reviewsById.Add(review.RowId, review);
        }
    }

    private static HashSet<string> GetSafeInitialSelectionPaths(FileOrganizationPlan plan)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var safePaths = new HashSet<string>(comparer);
        foreach (var unit in plan.Items.GroupBy(item =>
                     item.UnitId == Guid.Empty
                         ? item.OriginalPath
                         : item.UnitId.ToString()))
        {
            if (unit.All(item =>
                    HomeWorkflowState.IsSafeForInitialSelection(item) &&
                    !FileOrganizationNoOp.IsSameFileDestination(item, plan.Action) &&
                    !FileOrganizationNoOp.HasAlreadyOrganizedMessage(item)))
            {
                foreach (var item in unit)
                    safePaths.Add(item.OriginalPath);
            }
        }

        return safePaths;
    }

    [RelayCommand]
    private void ClearMatches()
    {
        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
        foreach (var row in MatchedFiles.Where(row => row.IsPendingPreview).ToList())
            MatchedFiles.Remove(row);
        StatusMessage = HasCompletedBatch
            ? "Pending preview cleared. Completed items remain."
            : "Matches cleared.";
    }

    [RelayCommand]
    private void PasteFiles()
    {
        // Placeholder for clipboard paste — will be wired in Phase 2
        _notificationService?.ShowInfo("Clipboard paste coming soon.");
    }

    /// <summary>
    /// Adds files to the original files pane programmatically (for drag-and-drop).
    /// Handles both files and folders — folders are scanned recursively.
    /// </summary>
    public void AddFiles(IEnumerable<string> filePaths) =>
        AddFiles(filePaths, invalidateExisting: true);

    private void AddFiles(
        IEnumerable<string> filePaths,
        bool invalidateExisting)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var existingPaths = OriginalFiles
            .Select(file => file.FilePath)
            .ToHashSet(comparer);
        var newItems = new List<FileItemViewModel>();
        var sawValidPath = false;
        foreach (var path in filePaths)
        {
            // If path is a directory, queue a scan
            if (Directory.Exists(path))
            {
                _ = ScanDroppedFolderAsync(path);
                continue;
            }

            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists) continue;
            sawValidPath = true;
            if (!existingPaths.Add(fileInfo.FullName)) continue;

            newItems.Add(new FileItemViewModel
            {
                OriginalFileName = fileInfo.Name,
                NewFileName = fileInfo.Name,
                FilePath = fileInfo.FullName,
                FileExtension = fileInfo.Extension.TrimStart('.').ToLowerInvariant(),
                OriginalFolder = fileInfo.DirectoryName ?? string.Empty,
                MediaType = GetMediaType(fileInfo.Extension),
                MatchConfidence = 0,
                IsSelected = true
            });
        }

        if (sawValidPath && (newItems.Count > 0 || invalidateExisting))
        {
            InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
            foreach (var row in MatchedFiles.Where(row => row.IsPendingPreview).ToList())
                MatchedFiles.Remove(row);
        }

        if (newItems.Count > 0)
        {
            foreach (var item in newItems)
                OriginalFiles.Add(item);
            _hasExplicitSourceSelection = true;
        }

        UpdateStatusMessage();
    }

    /// <summary>
    /// Adds a batch of dropped files and folders through the production discovery pipeline.
    /// </summary>
    public async Task AddDroppedPathsAsync(IEnumerable<string> paths)
    {
        var gateAcquired = false;
        var terminalStatus = string.Empty;
        if (Interlocked.Increment(ref _pendingDropBatches) == 1)
        {
            BeginProcessing(scanning: true);
            StatusMessage = "Adding dropped items...";
        }
        try
        {
            await _dropBatchGate.WaitAsync();
            gateAcquired = true;

            ArgumentNullException.ThrowIfNull(paths);
            var preset = SelectedPreset;
            var scanRoots = paths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath)
                .Distinct(OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal)
                .ToArray();
            if (scanRoots.Length == 0)
            {
                terminalStatus = "No files or folders were found in the dropped items.";
                return;
            }

            var selectedFolder = scanRoots.FirstOrDefault(Directory.Exists);
            if (selectedFolder is not null)
                SelectedFolder = selectedFolder;

            StatusMessage = selectedFolder is null
                ? "Adding dropped files..."
                : $"Scanning {Path.GetFileName(selectedFolder)}...";
            var beforeCount = OriginalFiles.Count;
            var discoveredPaths = await Task.Run(() =>
                _mediaFileDiscovery.ScanMany(
                    scanRoots,
                    recursive: true,
                    path => ProductionWorkflowSettings.CreateFilterOptions(
                        File.Exists(path) ? Path.GetDirectoryName(path)! : path,
                        preset,
                        includeSubtitles: true,
                        includeSidecars: false)));
            AddFiles(discoveredPaths, invalidateExisting: false);

            if (OriginalFiles.Count > beforeCount)
            {
                _autoMatchAfterDropBatch = true;
            }
            else
            {
                _notificationService?.ShowWarning(
                    "No new supported media files were found in the dropped items.");
                terminalStatus =
                    "No new supported media files were found in the dropped items.";
            }
        }
        catch (Exception ex)
        {
            ReportDroppedItemsError(ex);
            terminalStatus = "Could not add the dropped items. Check Logs & Diagnostics for details.";
        }
        finally
        {
            if (gateAcquired)
                _dropBatchGate.Release();

            var isFinalBatch = Interlocked.Decrement(ref _pendingDropBatches) == 0;
            if (isFinalBatch)
            {
                if (string.IsNullOrEmpty(terminalStatus))
                    UpdateStatusMessage();
                else
                    StatusMessage = terminalStatus;
                EndProcessing(scanning: true);
            }

            if (isFinalBatch)
            {
                var autoMatch = _autoMatchAfterDropBatch;
                _autoMatchAfterDropBatch = false;
                if (autoMatch && AutoMatchOnDrop && CanMatchFiles)
                    await MatchWithDatasourceOverrideAsync(ActiveDatasource);
            }
        }
    }

    /// <summary>Reports a native storage-item or discovery failure for a dropped batch.</summary>
    public void ReportDroppedItemsError(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        _logger.LogError(ex, "Failed to add dropped files and folders");
        _notificationService?.ShowError(
            "Media Match could not add the dropped files or folders. " +
            "Open Logs & Diagnostics for details.");
    }

    /// <summary>
    /// Scans a dropped folder for media files, with progress feedback.
    /// </summary>
    public async Task ScanDroppedFolderAsync(string folderPath)
    {
        await AddDroppedPathsAsync(new[] { folderPath });
    }

    private async Task ScanFolderAsync(string folderPath)
    {
        var options = ProductionWorkflowSettings.CreateFilterOptions(
            folderPath,
            SelectedPreset,
            includeSubtitles: true,
            includeSidecars: false);

        var discovered = await Task.Run(() =>
            _mediaFileDiscovery.Scan(
                    folderPath,
                    recursive: true,
                    options)
                .ToArray());
        AddFiles(discovered);
    }

    private static string GetMediaType(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".srt" or ".sub" or ".idx" or ".ssa" or ".ass" => "Subtitle",
            _ => "Video"
        };
    }

    private static MediaType GetMediaType(FileOrganizationPlan plan, string originalPath) =>
        plan.Items.FirstOrDefault(item =>
            string.Equals(item.OriginalPath, originalPath, StringComparison.OrdinalIgnoreCase))?.MediaType
        ?? MediaType.Unknown;

    private sealed record PreviewConfiguration(
        IReadOnlyDictionary<string, string> Patterns, string OutputRoot, bool InPlace)
    {
        public string RootFor(string path) => InPlace ? SourceFolder(path) : OutputRoot;

        public FileOrganizationResult ResolveDestination(FileOrganizationResult preview) =>
            InPlace
                ? RenamePlanDestinationNormalizer.NormalizeInPlace(OutputRoot, preview)
                : preview;
    }

    private static string SourceFolder(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new InvalidOperationException($"Cannot determine the source folder for {path}.");

    private async Task<PreviewConfiguration> GetPreviewConfigurationAsync(
        IReadOnlyList<string> filePaths)
    {
        var settings = _settingsRepository is null
            ? new AppSettings()
            : await _settingsRepository.LoadAsync();
        var identityPaths = filePaths.ToDictionary(
            path => path,
            path => CompanionFileMatcher.FindOwningPrimary(path, filePaths) ?? path,
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        var patterns = filePaths.ToDictionary(
            path => path,
            path => _workflowSettings.SelectRenamePattern(
                settings,
                identityPaths[path],
                preset: SelectedPreset),
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(SelectedPreset?.OutputFolder))
        {
            return new PreviewConfiguration(
                patterns,
                Path.GetFullPath(SelectedPreset.OutputFolder),
                InPlace: false);
        }

        if (SelectedPreset?.InPlace == true &&
            string.IsNullOrWhiteSpace(SelectedPreset.OutputFolder))
        {
            var sourceRoot = RenamePlanDestinationNormalizer.GetCommonSourceRoot(filePaths);
            return new PreviewConfiguration(patterns, sourceRoot, InPlace: true);
        }

        var detector = new MediaDetector();
        var outputRoots = filePaths
            .Select(path =>
                detector.DetectMediaType(identityPaths[path]) == MediaType.Movie
                    ? settings.OutputFolders.MoviesRoot
                    : settings.OutputFolders.SeriesRoot)
            .Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .ToList();

        if (outputRoots.All(string.IsNullOrWhiteSpace))
        {
            var planRoot = RenamePlanDestinationNormalizer.GetCommonSourceRoot(filePaths);
            return new PreviewConfiguration(patterns, planRoot, InPlace: true);
        }
        if (outputRoots.Count > 1)
        {
            throw new InvalidOperationException(
                "Movies and TV files require different output roots. Select a preset output folder or process each media type separately.");
        }

        return new PreviewConfiguration(patterns, Path.GetFullPath(outputRoots[0]), InPlace: false);
    }
    private void UpdateStatusMessage()
    {
        if (OriginalFiles.Count == 0)
        {
            StatusMessage = "No files loaded. Add files to begin.";
        }
        else
        {
            StatusMessage = $"{OriginalFiles.Count} file(s) loaded";
        }
    }

    private async Task RefreshCanUndoAsync()
    {
        if (_undoService is not null && _completedBatchId is not null)
        {
            try
            {
                CanUndo = await GetUndoSessionAsync(_completedBatchId.Value) is not null;
            }
            catch
            {
                CanUndo = false;
            }
        }
        else
        {
            CanUndo = false;
        }
    }

    private async Task<HistorySessionViewModel?> GetUndoSessionAsync(Guid sessionId)
    {
        if (_undoService is null)
            return null;

        var journal = await _undoService.GetJournalAsync();
        var entries = journal
            .Where(entry =>
                entry.SessionId == sessionId &&
                entry.State is UndoEntryState.Committed or UndoEntryState.RollbackFailed)
            .ToList();

        return entries.Count == 0 ? null : new HistorySessionViewModel(entries);
    }

    private void SetCompletedBatch(
        Guid batchId,
        string outputRoot,
        int completedItemCount,
        bool canUndo)
    {
        _completedBatchId = batchId;
        _completedOutputRoot = outputRoot;
        _completedItemCount = completedItemCount;
        CanUndo = canUndo;
        NotifyReviewStateChanged();
    }

    private void ResetCompletedBatch()
    {
        _completedBatchId = null;
        _completedOutputRoot = string.Empty;
        _completedItemCount = 0;
        _hasCompletedApplication = false;
        CanUndo = false;
        NotifyReviewStateChanged();
    }

    private void RestoreCompletedRows(string originalPath, string newPath)
    {
        foreach (var row in MatchedFiles.Where(row =>
            row.IsCompleted &&
            (string.Equals(row.FilePath, originalPath, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(row.AppliedPath, newPath, StringComparison.OrdinalIgnoreCase))))
        {
            row.ClearCompletedState(restoreOriginalPath: true);
            row.ResetReviewAfterUndo();
        }

        foreach (var row in OriginalFiles.Where(row =>
            row.IsCompleted &&
            string.Equals(row.AppliedPath, newPath, StringComparison.OrdinalIgnoreCase)))
        {
            row.ClearCompletedState(restoreOriginalPath: true);
        }

        _completedItemCount = Math.Max(0, _completedItemCount - 1);
        if (_completedItemCount == 0)
            ResetCompletedBatch();
        else
            NotifyReviewStateChanged();
    }

#if !MEDIAMATH_TESTS
    private async Task<string?> PromptForDestinationFileNameAsync(
        FileItemViewModel row)
    {
        var textBox = new TextBox
        {
            Text = row.PreviewDestinationFileName,
            Header = "New filename",
            PlaceholderText = "New file name",
            SelectionStart = 0,
            SelectionLength = Path.GetFileNameWithoutExtension(
                row.PreviewDestinationFileName).Length
        };
        AutomationProperties.SetName(textBox, "New destination filename");
        AutomationProperties.SetAutomationId(textBox, "DestinationFileNameInput");
        var validation = new InfoBar
        {
            Severity = InfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false
        };
        AutomationProperties.SetAutomationId(validation, "DestinationFileNameValidation");
        AutomationProperties.SetLiveSetting(
            validation,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.GetDescribedBy(textBox).Add(validation);
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(textBox);
        content.Children.Add(validation);
        var dialog = new ContentDialog
        {
            Title = "Edit destination filename",
            Content = content,
            PrimaryButtonText = "Update",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        CancellationTokenSource? validationCts = null;
        async Task UpdateValidationAsync()
        {
            validationCts?.Cancel();
            var current = new CancellationTokenSource();
            validationCts?.Dispose();
            validationCts = current;
            dialog.IsPrimaryButtonEnabled = false;
            await Task.Delay(100, current.Token);
            var text = textBox.Text;
            var message = await Task.Run(
                () => GetDestinationFileNameValidationError(row, text),
                current.Token);
            if (current.IsCancellationRequested)
                return;

            var changed = !string.Equals(
                validation.Message,
                message,
                StringComparison.Ordinal);
            validation.Message = message;
            validation.IsOpen = !string.IsNullOrWhiteSpace(message);
            AutomationProperties.SetName(validation, message);
            dialog.IsPrimaryButtonEnabled = string.IsNullOrWhiteSpace(message);
            if (changed && !string.IsNullOrWhiteSpace(message))
            {
                validation.DispatcherQueue.TryEnqueue(() =>
                    FrameworkElementAutomationPeer.FromElement(validation)
                        ?.RaiseAutomationEvent(
                            AutomationEvents.LiveRegionChanged));
            }
        }
        textBox.TextChanged += async (_, _) =>
        {
            try
            {
                await UpdateValidationAsync();
            }
            catch (OperationCanceledException)
            {
            }
        };
        try
        {
            await UpdateValidationAsync();
            return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary
                ? textBox.Text
                : null;
        }
        finally
        {
            validationCts?.Cancel();
            validationCts?.Dispose();
        }
    }

    private static async Task<string?> PromptForDestinationFolderAsync(
        FileItemViewModel row)
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private async Task<bool> ConfirmUndoSessionAsync(HistorySessionViewModel session)
    {
        var dialog = new ContentDialog
        {
            Title = "Revert Batch",
            Content = $"Revert {session.FileCount} file{(session.FileCount == 1 ? string.Empty : "s")} from {session.FormattedTimestamp}? Files from other history sessions will not be changed.",
            PrimaryButtonText = "Revert Batch",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmReplaceAsync(int count)
    {
        var dialog = new ContentDialog
        {
            Title = "Replace reviewed existing files?",
            Content =
                $"{count} existing destination file{(count == 1 ? string.Empty : "s")} " +
                "will be displaced before the reviewed operation. " +
                "The exact reviewed bytes are recorded for rollback and undo. " +
                "Replace is cancelled if any file changes.",
            PrimaryButtonText = "Replace reviewed files",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }
#endif

    /// <summary>
    /// Shows the match selection dialog when opportunistic matching returns candidates.
    /// </summary>
    public async Task<MatchSelection?> ShowMatchSelectionDialogAsync(
        string fileName,
        IEnumerable<MatchSuggestion> suggestions,
        MediaType mediaType,
        bool providerIdOnly = false)
    {
        var vm = new MatchSelectionViewModel();
        vm.LoadSuggestions(
            fileName,
            suggestions,
            mediaType,
            GetExactIdProviderNames(),
            providerIdOnly);

        if (MatchDialogPresenter is not null)
            return await MatchDialogPresenter(vm);
#if MEDIAMATH_TESTS
        return null;
#else
        var dialog = new MatchSelectionDialog(vm);

        var result = await GetDialogService().ShowAsync(dialog);
        return result == ContentDialogResult.Primary ? vm.SelectedSelection : null;
#endif
    }

#if MEDIAMATH_TESTS
    private static Task<string?> PromptForDestinationFileNameAsync(
        FileItemViewModel row) =>
        Task.FromResult<string?>(null);

    private static Task<string?> PromptForDestinationFolderAsync(
        FileItemViewModel row) =>
        Task.FromResult<string?>(null);

    private static Task<bool> ConfirmUndoSessionAsync(HistorySessionViewModel session) =>
        Task.FromResult(false);
#endif

    // ── Preset support ──────────────────────────────────────────────

    private static readonly string[] MatchModeValues = ["opportunistic", "strict"];
    private static readonly RenameAction[] RenameActionValues =
        [RenameAction.Move, RenameAction.Copy, RenameAction.Hardlink, RenameAction.Symlink,
            RenameAction.Reflink, RenameAction.Clone, RenameAction.Test];

    private RenameAction GetSelectedRenameAction() =>
        RenameActionValues[Math.Clamp(SelectedRenameActionIndex, 0, RenameActionValues.Length - 1)];

    private List<string> GetFilesToMatch()
    {
        var source = _hasExplicitSourceSelection
            ? OriginalFiles.Where(file => file.IsSelected)
            : OriginalFiles;
        return source.Select(file => file.FilePath).ToList();
    }

    private void ResetSourceSelectionIntent()
    {
        _hasExplicitSourceSelection = false;
        NotifyReviewStateChanged();
    }

    private void PreserveSourceSelectionIntent() =>
        NotifyReviewStateChanged();

    private void NotifyReviewSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedReviewedFileCount));
        OnPropertyChanged(nameof(AreAllReviewedFilesSelected));
        OnPropertyChanged(nameof(AreAllRowsIncluded));
        OnPropertyChanged(nameof(ApplyButtonLabel));
        OnPropertyChanged(nameof(FileCountDisplay));
    }

    private bool IsCurrentWorkflow(long version) => version == Interlocked.Read(ref _workflowVersion);

    private bool IsCurrentPlan(long version, FileOrganizationPlan plan) =>
        IsCurrentWorkflow(version) && ReferenceEquals(_approvedPlan, plan);

    private void InvalidateApprovedPlan(
        bool preserveCompletedApplication = false,
        RenameAction? failedAction = null)
    {
        Interlocked.Increment(ref _workflowVersion);
        var stateChanged =
            _approvedPlan is not null ||
            _hasCompletedApplication != preserveCompletedApplication ||
            _failedAction != failedAction;
        _approvedPlan = null;
        _previewConfiguration = null;
        _hasCompletedApplication = preserveCompletedApplication;
        _failedAction = failedAction;
        if (SelectedConflictPolicyIndex != 0)
        {
            SelectedConflictPolicyIndex = 0;
            OnPropertyChanged(nameof(SelectedConflictPolicyLabel));
            OnPropertyChanged(nameof(ConflictPolicyButtonLabel));
            OnPropertyChanged(nameof(IsAskConflictPolicy));
            OnPropertyChanged(nameof(IsSkipConflictPolicy));
            OnPropertyChanged(nameof(IsAutoNumberConflictPolicy));
            OnPropertyChanged(nameof(IsReplaceConflictPolicy));
        }
        NotifyConflictPolicyStateChanged();
        if (!stateChanged) return;
        NotifyReviewStateChanged();
    }

    private void NotifyWorkflowGuidanceChanged()
    {
        OnPropertyChanged(nameof(WorkflowStepTitle));
        OnPropertyChanged(nameof(CompactWorkflowTitle));
        OnPropertyChanged(nameof(WorkflowGuidance));
        OnPropertyChanged(nameof(WorkflowSeverity));
    }

    private void NotifyReviewStateChanged()
    {
        OnPropertyChanged(nameof(HasDestinationConflicts));
        OnPropertyChanged(nameof(DestinationConflictCount));
        OnPropertyChanged(nameof(ApplyConflictPolicyLabel));
        OnPropertyChanged(nameof(HasSelectableReviewedFiles));
        OnPropertyChanged(nameof(HasReviewRows));
        OnPropertyChanged(nameof(HasSelectableInclusionRows));
        OnPropertyChanged(nameof(AreAllRowsIncluded));
        OnPropertyChanged(nameof(PrimaryAction));
        OnPropertyChanged(nameof(ApplyButtonLabel));
        SelectAllReviewedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyRenames));
        OnPropertyChanged(nameof(CanMatchFiles));
        NotifyWorkflowGuidanceChanged();
        MatchCommand.NotifyCanExecuteChanged();
        ChooseMatchCommand.NotifyCanExecuteChanged();
        MatchByProviderIdCommand.NotifyCanExecuteChanged();
        MatchWithDatasourceCommand.NotifyCanExecuteChanged();
        EditDestinationFileNameCommand.NotifyCanExecuteChanged();
        ChooseDestinationFolderCommand.NotifyCanExecuteChanged();
        SkipReviewedUnitCommand.NotifyCanExecuteChanged();
        AutoNumberReviewedUnitCommand.NotifyCanExecuteChanged();
        ReplaceReviewedUnitCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        TestPlanCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasCompletedBatch));
        OnPropertyChanged(nameof(CanClearCompleted));
        OnPropertyChanged(nameof(CanOpenCompletedFolder));
        OnPropertyChanged(nameof(CompletedBatchSummary));
        OnPropertyChanged(nameof(CompletedBatchId));
        ClearCompletedCommand.NotifyCanExecuteChanged();
        OpenCompletedFolderCommand.NotifyCanExecuteChanged();
        NotifyConflictPolicyStateChanged();
    }

    private void NotifyConflictPolicyStateChanged()
    {
        OnPropertyChanged(nameof(ConflictPolicyButtonLabel));
        OnPropertyChanged(nameof(DestinationConflictCount));
        OnPropertyChanged(nameof(ApplyConflictPolicyLabel));
        OnPropertyChanged(nameof(CanApplyBatchConflictPolicy));
        ApplyBatchConflictPolicyCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Loads presets from persisted settings into the Presets collection.</summary>
    public async Task LoadPresetsAsync()
    {
        if (_settingsRepository is null) return;

        try
        {
            var settings = await _settingsRepository.LoadAsync();
            SelectedPreset = null;
            Presets.Clear();
            foreach (var p in settings.Presets)
                Presets.Add(p);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load presets");
        }
    }

    /// <summary>Applies the selected preset's settings to the current session.</summary>
    partial void OnSelectedPresetChanged(PresetDefinitionSettings? value)
    {
        OnPropertyChanged(nameof(HasActivePreset));
        OnPropertyChanged(nameof(PresetsButtonText));
        _notificationService?.Clear();
        InvalidateApprovedPlan();
        MatchedFiles.Clear();
        if (value is null)
        {
            ActiveDatasource = "auto";
            ActiveDatasourceLabel = "Auto";
            ActiveMatchMode = "smart";
            SelectedModeIndex = 0;
            SelectedRenameActionIndex = 0;
            PresetDatasourceWarning = string.Empty;
            return;
        }
        ApplyPreset(value);
    }

    /// <summary>Maps a preset definition to the current session options.</summary>
    public void ApplyPreset(PresetDefinitionSettings preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        _logger.LogInformation("Applying preset '{Name}'", preset.Name);

        var originalDatasource = preset.Datasource;
        var normalizedDatasource = NormalizeDatasource(originalDatasource);
        PresetDatasourceWarning = string.Empty;
        if (!IsSupportedDatasource(originalDatasource))
        {
            PresetDatasourceWarning =
                $"The preset datasource '{originalDatasource}' is no longer available. Auto is used instead.";
            StatusMessage = PresetDatasourceWarning;
            _logger.LogWarning(
                "Preset {PresetName} uses unsupported datasource {Datasource}; using automatic matching",
                preset.Name,
                originalDatasource);
        }

        var (category, label) = CategorizeDatasource(normalizedDatasource);
        ActiveDatasource = normalizedDatasource;
        ActiveMatchMode = category;
        ActiveDatasourceLabel = label;

        // Match mode → SelectedModeIndex (0 = opportunistic, 1 = strict)
        var modeIdx = Array.IndexOf(MatchModeValues, preset.MatchMode);
        if (modeIdx >= 0) SelectedModeIndex = modeIdx;

        // Rename action → SelectedRenameActionIndex
        var actionIdx = Array.IndexOf(RenameActionValues, preset.RenameActionType);
        if (actionIdx >= 0) SelectedRenameActionIndex = actionIdx;

        // If the preset specifies an input folder, load it
        if (!string.IsNullOrWhiteSpace(preset.InputFolder) && Directory.Exists(preset.InputFolder))
        {
            SelectedFolder = preset.InputFolder;
            var options = ProductionWorkflowSettings.CreateFilterOptions(
                preset.InputFolder,
                preset);
            AddFiles(_mediaFileDiscovery.Scan(
                preset.InputFolder,
                recursive: true,
                options));
        }

        if (!string.IsNullOrEmpty(PresetDatasourceWarning))
            _notificationService?.ShowWarning(PresetDatasourceWarning);
        else
            _notificationService?.ShowInfo($"Preset \"{preset.Name}\" applied. Choose Match to create a reviewed plan.");
    }

    /// <summary>Opens the preset editor dialog to manage presets.</summary>
#if !MEDIAMATH_TESTS
    [RelayCommand]
    private async Task EditPresetsAsync(CancellationToken cancellationToken)
    {
        if (_settingsRepository is null) return;

        try
        {
            var settings = await _settingsRepository.LoadAsync(cancellationToken);
            var presets = settings.Presets.ToList();

            var dialog = new PresetManagerDialog(
                presets,
                GetDialogService(),
                App.GetService<Core.Expressions.IExpressionEngine>(),
                async (updatedPresets, token) =>
                {
                    await PresetManagerSession.SavePresetsAsync(
                        _settingsRepository,
                        updatedPresets,
                        token);
                    await LoadPresetsAsync();
                    _notificationService?.ShowSuccess("Preset saved");
                },
                App.GetService<IMediaProviderRegistry>());

            await dialog.ShowManagedAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to manage presets");
            _notificationService?.ShowError($"Failed to manage presets: {ex.Message}");
        }
    }
#endif

#if !MEDIAMATH_TESTS
    private IDialogService GetDialogService() =>
        _dialogService ?? App.GetService<IDialogService>();
#endif

    /// <summary>
    /// Maps a datasource string to its mode category and display label.
    /// </summary>
    private (string Category, string Label) CategorizeDatasource(string datasource)
    {
        var category = datasource switch
        {
            "tvmaze" or "tvdb" or "tmdb_tv" or "omdb_tv" => "episode",
            "imdb-local" or "omdb" or "tmdb" or "wikidata" => "movie",
            _ => "smart"
        };
        return (category, GetDatasourceDisplayName(datasource));
    }

    public string GetDatasourceDisplayName(string datasource)
    {
        if (datasource.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "Auto";

        var registered = _datasourceCatalog.FindProvider(datasource);
        if (registered is not null)
            return FileItemViewModel.NormalizeProviderDisplayName(registered.DisplayName);

        var fallback = _datasourceCatalog.Get(datasource);
        if (fallback.SelectionValue == "auto")
            return FileItemViewModel.NormalizeProviderDisplayName(datasource);

        var suffix = fallback.Label.IndexOf(" (", StringComparison.Ordinal);
        return FileItemViewModel.NormalizeProviderDisplayName(
            suffix < 0 ? fallback.Label : fallback.Label[..suffix]);
    }

    private bool HasExactIdProvider(MediaType mediaType)
    {
        if (_matchingPipeline is not IExactMatchingPipeline exactPipeline)
            return false;

        if (mediaType != MediaType.Unknown)
            return exactPipeline.GetExactIdProviderNames(mediaType).Count > 0;

        return exactPipeline.GetExactIdProviderNames(MediaType.Movie).Count > 0 ||
            exactPipeline.GetExactIdProviderNames(MediaType.TvSeries).Count > 0;
    }

    private IReadOnlyDictionary<MediaType, IReadOnlyList<string>>
        GetExactIdProviderNames()
    {
        if (_matchingPipeline is not IExactMatchingPipeline exactPipeline)
            return new Dictionary<MediaType, IReadOnlyList<string>>();

        return new Dictionary<MediaType, IReadOnlyList<string>>
        {
            [MediaType.Movie] =
                exactPipeline.GetExactIdProviderNames(MediaType.Movie),
            [MediaType.TvSeries] =
                exactPipeline.GetExactIdProviderNames(MediaType.TvSeries),
            [MediaType.Anime] =
                exactPipeline.GetExactIdProviderNames(MediaType.Anime)
        };
    }

    private bool IsSupportedDatasource(string? datasource)
    {
        if (string.IsNullOrWhiteSpace(datasource))
            return false;
        if (datasource.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return true;
        return _datasourceCatalog.Get(datasource).SelectionValue != "auto" ||
            _datasourceCatalog.FindProvider(datasource) is not null;
    }

    private string NormalizeDatasource(string? datasource)
    {
        if (string.IsNullOrWhiteSpace(datasource))
            return "auto";

        var menuItem = _datasourceCatalog.Get(datasource.Trim());
        if (menuItem.SelectionValue != "auto")
            return menuItem.SelectionValue;

        return _datasourceCatalog.FindProvider(datasource)?.Id ?? "auto";
    }

    private static void Enqueue(Action action)
    {
#if MEDIAMATH_TESTS
        action();
#else
        App.MainWindow.DispatcherQueue.TryEnqueue(() => action());
#endif
    }

    private static Task EnqueueAndWaitAsync(Action action)
    {
#if MEDIAMATH_TESTS
        action();
        return Task.CompletedTask;
#else
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!App.MainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    action();
                    completion.SetResult();
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }))
        {
            completion.SetException(
                new InvalidOperationException("Could not enqueue a review update."));
        }

        return completion.Task;
#endif
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
