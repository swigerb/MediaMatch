using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
#if !MEDIAMATH_TESTS
using MediaMatch.App.Dialogs;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>Pure presentation rules for the Home matching workflow.</summary>
public static class HomeWorkflowState
{
    public const double SafeInitialSelectionConfidence = 0.85;

    public const string UnavailableActionMessage =
        "The selected file action isn't available. Use Move, Copy, or Symlink.";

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
        int alreadyOrganizedCount = 0)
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
        int alreadyOrganizedCount = 0)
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
    private readonly ILogger<HomeViewModel> _logger;
    private readonly Func<HistorySessionViewModel, Task<bool>> _confirmUndoSession;
#if !MEDIAMATH_TESTS
    private readonly IDialogService? _dialogService;
#endif
    private readonly SemaphoreSlim _dropBatchGate = new(1, 1);
    private CancellationTokenSource? _batchCts;
    private NotificationService? _notificationService;
    private FileOrganizationPlan? _approvedPlan;
    private PreviewConfiguration? _previewConfiguration;
    private bool _hasCompletedApplication;
    private RenameAction? _failedAction;
    private bool _hasExplicitSourceSelection;
    private bool _updatingSelection;
    private int _pendingDropBatches;
    private Guid? _completedBatchId;
    private string _completedOutputRoot = string.Empty;
    private int _completedItemCount;

    /// <summary>Left pane: original files loaded by the user.</summary>
    public ObservableCollection<FileItemViewModel> OriginalFiles { get; } = [];

    /// <summary>Right pane: matched/renamed file previews.</summary>
    public ObservableCollection<FileItemViewModel> MatchedFiles { get; } = [];

    /// <summary>One stable, virtualized row collection containing both Source and Matched data.</summary>
    public ObservableCollection<PairedReviewItemViewModel> PairedReviewRows { get; } = [];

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

    /// <summary>Optional review hook for testing same-series batch propagation.</summary>
    public Func<
        string,
        IReadOnlyList<MatchIdentity>,
        MediaType,
        Task<(MatchSelection? Selection, bool ApplySeriesChoice)>>?
        MatchReviewSelector { get; set; }

    /// <summary>Optional filename recovery prompt used by tests and alternate heads.</summary>
    public Func<FileItemViewModel, Task<string?>>? DestinationFileNameEditor { get; set; }

    /// <summary>Optional destination folder picker used by tests and alternate heads.</summary>
    public Func<FileItemViewModel, Task<string?>>? DestinationFolderSelector { get; set; }

    /// <summary>Optional completed-folder launcher used by tests and alternate heads.</summary>
    public Func<string, Task<bool>>? FolderOpener { get; set; }

    /// <summary>Optional confirmation override used by UI contract tests.</summary>
    public Func<HistorySessionViewModel, Task<bool>>? ConfirmUndoSessionOverride { get; set; }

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

    /// <summary>Active match mode category: "none", "episode", "movie", "music", or "smart".</summary>
    [ObservableProperty]
    public partial string ActiveMatchMode { get; set; } = "none";

    /// <summary>Display label for the currently active datasource (e.g., "TheTVDB").</summary>
    [ObservableProperty]
    public partial string ActiveDatasourceLabel { get; set; } = "Auto";

    /// <summary>Stable datasource value used by the next Match operation.</summary>
    [ObservableProperty]
    public partial string ActiveDatasource { get; set; } = "auto";

    /// <summary>Gets the last datasource recovery warning for the active preset.</summary>
    [ObservableProperty]
    public partial string PresetDatasourceWarning { get; set; } = string.Empty;

    /// <summary>Whether a match mode is currently active.</summary>
    public bool HasActiveMatchMode => ActiveMatchMode != "none" && !string.IsNullOrEmpty(ActiveMatchMode);

    /// <summary>Display text for the active mode banner (e.g., "Episode Mode — TheTVDB").</summary>
    public string ActiveMatchModeDisplay => ActiveMatchMode switch
    {
        "episode" => $"Episode Mode — {ActiveDatasourceLabel}",
        "movie"   => $"Movie Mode — {ActiveDatasourceLabel}",
        "music"   => $"Music Mode — {ActiveDatasourceLabel}",
        "smart"   => $"Smart Mode — {ActiveDatasourceLabel}",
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
        _approvedPlan is not null &&
        !IsProcessing &&
        MatchedFiles.Any(file => file.IsReadyPreview);

    /// <summary>Gets the checked state of the Matched Names select-all control.</summary>
    public bool? AreAllReviewedFilesSelected =>
        SelectionState(
            SelectedReviewedFileCount,
            MatchedFiles.Count(file => file.IsReadyPreview));

    private static bool? SelectionState(int selected, int total) =>
        selected == 0 ? false : selected == total ? true : null;

    /// <summary>Gets a formatted display string showing original and matched file counts.</summary>
    public string FileCountDisplay =>
        $"{OriginalFiles.Count} file(s) | {MatchedCount} matched | " +
        $"{SelectedReviewedFileCount}/{MatchedFiles.Count(file => file.IsReadyPreview)} selected for Apply | " +
        $"{NeedsReviewCount} needs review";

    public string ShellStatusMessage => StatusMessage;

    public string ShellStatusMetrics => FileCountDisplay;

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
        ["Move", "Copy", "Symlink"];

    /// <summary>Gets the display label for the selected file action.</summary>
    public string SelectedRenameActionLabel => GetSelectedRenameAction() switch
    {
        RenameAction.Move => "Move",
        RenameAction.Copy => "Copy",
        RenameAction.Hardlink => "Hard Link",
        RenameAction.Symlink => "Symlink",
        RenameAction.Reflink => "ReFS Clone",
        RenameAction.Clone => "Auto Clone",
        RenameAction.Test => "Test",
        _ => "Move"
    };

    /// <summary>Gets the screen-reader label for the selected file action.</summary>
    public string SelectedRenameActionAutomationName => $"File action: {SelectedRenameActionLabel}";

    /// <summary>Gets whether the reviewed plan can be applied with an available action.</summary>
    public bool CanApplyRenames =>
        HomeWorkflowState.CanApply(
            _approvedPlan is not null,
            IsProcessing,
            _approvedPlan?.Action == GetSelectedRenameAction(),
            SelectedReviewedFileCount,
            IsSelectedRenameActionAvailable);

    /// <summary>Gets whether the selected action is available in this preview release.</summary>
    public bool IsSelectedRenameActionAvailable =>
        GetSelectedRenameAction() is RenameAction.Move
            or RenameAction.Copy
            or RenameAction.Symlink;

    /// <summary>Gets whether contextual availability guidance should be shown.</summary>
    public bool IsSelectedRenameActionUnavailable => !IsSelectedRenameActionAvailable;

    public bool IsMoveRenameAction => GetSelectedRenameAction() == RenameAction.Move;
    public bool IsCopyRenameAction => GetSelectedRenameAction() == RenameAction.Copy;
    public bool IsSymlinkRenameAction => GetSelectedRenameAction() == RenameAction.Symlink;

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
        _hasExplicitSourceSelection,
        MatchedFiles.Count(file => file.IsAlreadyOrganized)).Title;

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
        hasExplicitSourceSelection: _hasExplicitSourceSelection,
        alreadyOrganizedCount: MatchedFiles.Count(file => file.IsAlreadyOrganized)).Message;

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
        MatchedFiles.Count(file => file.IsAlreadyOrganized));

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
        INavigationService? navigationService = null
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
                    foreach (var source in OriginalFiles)
                    {
                        if (string.Equals(source.FilePath, row.FilePath, StringComparison.OrdinalIgnoreCase))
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
        var rowsByPath = new Dictionary<string, FileItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in MatchedFiles)
        {
            if (!string.IsNullOrEmpty(row.FilePath))
                rowsByPath.TryAdd(row.ReviewSourcePath, row);
        }

        foreach (var source in sources ?? OriginalFiles)
        {
            source.ApplySourceMatch(
                rowsByPath.TryGetValue(source.FilePath, out var row) ? row : null);
        }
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
        OnPropertyChanged(nameof(SelectedRenameActionAutomationName));
        OnPropertyChanged(nameof(IsSelectedRenameActionAvailable));
        OnPropertyChanged(nameof(IsSelectedRenameActionUnavailable));
        OnPropertyChanged(nameof(IsMoveRenameAction));
        OnPropertyChanged(nameof(IsCopyRenameAction));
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
        IsProcessing = true;
        IsScanning = true;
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
            IsProcessing = false;
            IsScanning = false;
        }
    }
#endif

    [RelayCommand]
    private void RemoveSelected()
    {
        var selected = OriginalFiles.Where(f => f.IsSelected).ToList();
        RemoveFromList(selected.Select(file => file.FilePath));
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

    private async Task MatchWithDatasourceOverrideAsync(string? datasource)
    {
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

        IsProcessing = true;
        StatusMessage = "Matching files against metadata providers...";
        _notificationService?.Clear();
        MatchedFiles.Clear();
        InvalidateApprovedPlan();

        try
        {
            var configuration = await GetPreviewConfigurationAsync(filePaths);
            _previewConfiguration = configuration;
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
                CancellationToken.None);
            plan = CompanionPlanBuilder.Expand(
                plan,
                includeSubtitles: true,
                includeSidecars: true);
            plan = ValidatePlanSafety(plan).Plan;

            _approvedPlan = plan;
            var safeSelectionPaths = GetSafeInitialSelectionPaths(plan);
            var previewCount = 0;
            for (var i = 0; i < plan.Items.Count; i++)
            {
                var preview = plan.Items[i];
                var original = OriginalFiles.FirstOrDefault(file =>
                    string.Equals(
                        file.FilePath,
                        preview.OriginalPath,
                        StringComparison.OrdinalIgnoreCase));
                var matchedItem = FileItemViewModel.FromPreview(
                    preview,
                    original,
                    CanRecoverPlanItem(plan, preview.OriginalPath),
                    plan.Action);
                matchedItem.IsSelected = safeSelectionPaths.Contains(preview.OriginalPath);

                if (matchedItem.IsMatched)
                    previewCount++;
                Enqueue(() => MatchedFiles.Add(matchedItem));
            }

            var alreadyOrganizedCount = plan.Items.Count(item =>
                FileOrganizationNoOp.IsSameFileDestination(item, plan.Action) ||
                FileOrganizationNoOp.HasAlreadyOrganizedMessage(item));
            var needsReview = plan.Items.Count(item =>
                item.Success is false &&
                !IsSkipped(item));
            if (previewCount == 0 &&
                alreadyOrganizedCount == plan.Items.Count)
            {
                StatusMessage = FileOrganizationNoOp.Message;
                _notificationService?.ShowInfo(StatusMessage);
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
            _logger.LogError(ex, "Matching failed");
            StatusMessage = $"Match error: {ex.Message}";
            _notificationService?.ShowError($"Match error: {ex.Message}");
        }
        finally
        {
            IsProcessing = false;
        }
    }

    /// <summary>
    /// Builds a nonmutating Rename review from one explicitly selected Episodes series.
    /// </summary>
    public async Task PreviewEpisodesHandoffAsync(
        EpisodesRenameHandoffEventArgs handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        if (_previewService is not IOptionsRenamePreviewService previewService)
        {
            StatusMessage =
                "Episode handoff preview is unavailable for this matching pipeline.";
            return;
        }

        if (!IsSelectedRenameActionAvailable)
        {
            StatusMessage = HomeWorkflowState.UnavailableActionMessage;
            return;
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
        MatchedFiles.Clear();
        InvalidateApprovedPlan();
        if (compatiblePaths.Length == 0)
        {
            StatusMessage =
                "No loaded files have a season/episode identity compatible with the selected series.";
            _notificationService?.ShowError(StatusMessage);
            return;
        }

        IsProcessing = true;
        StatusMessage = $"Preparing an episode preview for \"{handoff.Series.Name}\"...";
        try
        {
            var configuration = await GetPreviewConfigurationAsync(compatiblePaths);
            _previewConfiguration = configuration;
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
                var groupPlan = await previewService.PreviewPlanAsync(
                    group.ToList(),
                    group.Key.Pattern,
                    group.Key.OutputRoot,
                    GetSelectedRenameAction(),
                    options,
                    CancellationToken.None);
                planItems.AddRange(
                    groupPlan.Items.Select(configuration.ResolveDestination));
            }

            var plan = CompanionPlanBuilder.Expand(
                new FileOrganizationPlan(
                    Guid.NewGuid(),
                    configuration.OutputRoot,
                    GetSelectedRenameAction(),
                    planItems),
                includeSubtitles: true,
                includeSidecars: true);
            plan = ValidatePlanSafety(plan).Plan;
            _approvedPlan = plan;
            var safeSelectionPaths = GetSafeInitialSelectionPaths(plan);
            var previewCount = 0;
            foreach (var preview in plan.Items)
            {
                var original = OriginalFiles.FirstOrDefault(file =>
                    comparer.Equals(file.FilePath, preview.OriginalPath));
                var matchedItem = FileItemViewModel.FromPreview(
                    preview,
                    original,
                    CanRecoverPlanItem(plan, preview.OriginalPath),
                    plan.Action);
                matchedItem.IsSelected = safeSelectionPaths.Contains(preview.OriginalPath);
                if (matchedItem.IsMatched)
                    previewCount++;
                Enqueue(() => MatchedFiles.Add(matchedItem));
            }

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
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Episode handoff preview failed for {SeriesName}",
                handoff.Series.Name);
            StatusMessage = $"Episode preview error: {ex.Message}";
            _notificationService?.ShowError(StatusMessage);
        }
        finally
        {
            IsProcessing = false;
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
        CancellationToken ct)
    {
        if (_previewService is not IMatchSelectionPreviewService selectionPreview)
            return plan;

        var reviewedItems = plan.Items.ToList();
        for (var index = 0; index < reviewedItems.Count; index++)
        {
            var preview = reviewedItems[index];
            if (!IsUnresolvedCandidatePrimary(
                    plan with { Items = reviewedItems },
                    preview))
                continue;

            var selection = await SelectMatchSelectionAsync(
                    preview.OriginalPath,
                    preview.Candidates!,
                    preview.MediaType,
                    ct)
                .ConfigureAwait(true);
            if (selection is null)
                continue;

            var selected = await selectionPreview
                .PreviewSelectedAsync(
                    preview.OriginalPath,
                    selection.Selection,
                    configuration.Patterns[preview.OriginalPath],
                    configuration.RootFor(preview.OriginalPath),
                    ct)
                .ConfigureAwait(true);
            if (selected.Success && selected.Identity is not null)
                reviewedItems[index] = configuration.ResolveDestination(selected);

            if (!selection.ApplySeriesChoice ||
                !selected.Success ||
                selected.Identity is null)
            {
                continue;
            }

            for (var targetIndex = 0; targetIndex < reviewedItems.Count; targetIndex++)
            {
                if (targetIndex == index ||
                    !CanPropagateSeriesSelection(
                        plan with { Items = reviewedItems },
                        preview,
                        reviewedItems[targetIndex],
                        selection.Selection,
                        selected.Identity))
                {
                    continue;
                }

                var target = reviewedItems[targetIndex];
                var propagated = await selectionPreview
                    .PreviewSelectedAsync(
                        target.OriginalPath,
                        selection.Selection,
                        configuration.Patterns[target.OriginalPath],
                        configuration.RootFor(target.OriginalPath),
                        ct)
                    .ConfigureAwait(true);
                if (propagated.Success && propagated.Identity is not null)
                    reviewedItems[targetIndex] = configuration.ResolveDestination(propagated);
            }
        }

        return plan with { Items = reviewedItems };
    }

    private static bool CanPropagateSeriesSelection(
        FileOrganizationPlan plan,
        FileOrganizationResult source,
        FileOrganizationResult target,
        MatchSelection selection,
        MatchIdentity selectedIdentity)
    {
        if (target.Success ||
            selection.ProviderId is null ||
            target.MediaType is not (MediaType.TvSeries or MediaType.Anime) ||
            target.Candidates is not { Count: > 0 } ||
            target.Warnings.Any(warning =>
                warning.Contains("Skipped by user", StringComparison.OrdinalIgnoreCase) ||
                warning.Contains("conflict", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!TryResolveRecoveryTarget(plan, target.OriginalPath, out var targetPrimary) ||
            !string.Equals(
                targetPrimary.OriginalPath,
                target.OriginalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var sourceSeries = EpisodeIdentityHint.Parse(source.OriginalPath).SeriesTitle;
        var targetSeries = EpisodeIdentityHint.Parse(target.OriginalPath).SeriesTitle;
        if (string.IsNullOrWhiteSpace(sourceSeries) ||
            string.IsNullOrWhiteSpace(targetSeries) ||
            !string.Equals(
                Normalization.NormalizeName(sourceSeries),
                Normalization.NormalizeName(targetSeries),
                StringComparison.Ordinal))
        {
            return false;
        }

        var parser = new ReleaseInfoParser();
        var sourceScope = GetSeriesFolderScope(source.OriginalPath, sourceSeries, parser);
        var targetScope = GetSeriesFolderScope(target.OriginalPath, targetSeries, parser);
        if (sourceScope.HasConflictingYears ||
            targetScope.HasConflictingYears ||
            (sourceScope.LibrarySeriesFolder is { } sourceFolder &&
             targetScope.LibrarySeriesFolder is { } targetFolder &&
             !string.Equals(
                 Normalization.NormalizeName(sourceFolder),
                 Normalization.NormalizeName(targetFolder),
                 StringComparison.Ordinal)))
        {
            return false;
        }

        var sourceYear = sourceScope.Year;
        var targetYear = targetScope.Year;
        var selectedYear = selectedIdentity.Year ?? selection.Year;
        if (sourceYear.HasValue &&
            selectedYear.HasValue &&
            sourceYear.Value != selectedYear.Value)
        {
            return false;
        }

        var expectedYear = selectedYear ?? sourceYear;
        if (targetYear.HasValue &&
            (!expectedYear.HasValue || targetYear.Value != expectedYear.Value))
        {
            return false;
        }

        return target.Candidates.Any(candidate =>
            string.Equals(
                candidate.ProviderId,
                selection.ProviderId,
                StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(
                 candidate.ProviderKey,
                 selection.ProviderName,
                 StringComparison.OrdinalIgnoreCase) ||
             string.Equals(
                 candidate.ProviderSource,
                 selection.ProviderName,
                 StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Resolves the series year from the filename, or from the series folder when the
    /// filename has none: the grandparent of a Season folder (Plex/Kodi layout), or a
    /// parent folder whose title matches the file's series title.
    /// </summary>
    private static SeriesFolderScope GetSeriesFolderScope(
        string path,
        string seriesTitle,
        ReleaseInfoParser parser)
    {
        var fileYear = parser.ParseYear(Path.GetFileName(path));
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(directory))
            return new SeriesFolderScope(fileYear, null, false);

        var folder = new DirectoryInfo(directory);
        string? librarySeriesFolder = null;
        int? folderYear = null;
        if (SeasonFolderRegex().IsMatch(folder.Name) && folder.Parent is { } seriesFolder)
        {
            librarySeriesFolder = seriesFolder.Name;
            folderYear = parser.ParseYear(seriesFolder.Name);
        }
        else if (string.Equals(
                     Normalization.NormalizeName(parser.CleanTitle(folder.Name)),
                     Normalization.NormalizeName(seriesTitle),
                     StringComparison.Ordinal))
        {
            folderYear = parser.ParseYear(folder.Name);
        }

        return new SeriesFolderScope(
            fileYear ?? folderYear,
            librarySeriesFolder,
            fileYear.HasValue && folderYear.HasValue && fileYear.Value != folderYear.Value);
    }

    private readonly record struct SeriesFolderScope(
        int? Year,
        string? LibrarySeriesFolder,
        bool HasConflictingYears);

    [GeneratedRegex(
        @"^(?:(?:season|series|s)[\s._-]*\d{1,4}|specials?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFolderRegex();

    private static bool IsUnresolvedCandidatePrimary(
        FileOrganizationPlan plan,
        FileOrganizationResult item)
    {
        if (item.Success ||
            item.Candidates is not { Count: > 1 } ||
            item.Warnings.Any(warning =>
                warning.Contains("Skipped by user", StringComparison.OrdinalIgnoreCase) ||
                warning.Contains("conflict", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return TryResolveRecoveryTarget(
                   plan,
                   item.OriginalPath,
                   out var primary) &&
               string.Equals(
                   primary.OriginalPath,
                   item.OriginalPath,
                   StringComparison.OrdinalIgnoreCase);
    }

    private async Task<ReviewedMatchSelection?> SelectMatchSelectionAsync(
        string filePath,
        IReadOnlyList<MatchIdentity> candidates,
        MediaType mediaType,
        CancellationToken ct,
        bool providerIdOnly = false)
    {
        ct.ThrowIfCancellationRequested();
        var previousStatus = StatusMessage;
        StatusMessage =
            $"Waiting for match selection for {Path.GetFileName(filePath)}...";
        try
        {
            if (MatchReviewSelector is not null)
            {
                var reviewed = await MatchReviewSelector(filePath, candidates, mediaType);
                return reviewed.Selection is null
                    ? null
                    : new ReviewedMatchSelection(
                        reviewed.Selection,
                        reviewed.ApplySeriesChoice);
            }

            if (MatchSelectionSelector is not null)
            {
                var selected = await MatchSelectionSelector(filePath, candidates, mediaType);
                return selected is null
                    ? null
                    : new ReviewedMatchSelection(selected, ApplySeriesChoice: false);
            }

            if (MatchCandidateSelector is not null)
            {
                var candidate = await MatchCandidateSelector(filePath, candidates);
                return candidate is null
                    ? null
                    : new ReviewedMatchSelection(
                        MatchSelection.FromIdentity(candidate),
                        ApplySeriesChoice: false);
            }

#if !MEDIAMATH_TESTS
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
                    identity.ProviderKey,
                    identity.Status,
                    identity.EpisodeTitle))
                .ToList();
            return await ShowReviewedMatchSelectionDialogAsync(
                filePath,
                suggestions,
                mediaType,
                providerIdOnly);
#else
            return await Task.FromResult<ReviewedMatchSelection?>(null);
#endif
        }
        finally
        {
            StatusMessage = previousStatus;
        }
    }

    [RelayCommand(CanExecute = nameof(CanChooseMatch))]
    private Task ChooseMatchAsync(FileItemViewModel? row) =>
        RecoverMatchAsync(row, providerIdOnly: false);

    [RelayCommand(CanExecute = nameof(CanEditReviewedMatch))]
    private Task EditMatchAsync(FileItemViewModel? row) =>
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

    [RelayCommand(CanExecute = nameof(CanEditRowDestination))]
    private async Task EditReviewDestinationAsync(FileItemViewModel? row)
    {
        if (row is null)
            return;

        var fileName = DestinationFileNameEditor is not null
            ? await DestinationFileNameEditor(row)
            : await PromptForDestinationFileNameAsync(row);
        if (fileName is not null)
            UpdateReviewedDestination(row, fileName, row.PreviewDestinationFolder);
    }

    [RelayCommand(CanExecute = nameof(CanRematchRow))]
    private async Task RematchRowAsync(FileItemViewModel? row)
    {
        if (row is null ||
            !TryResolveRecoveryTarget(row, out var primary) ||
            _approvedPlan is null ||
            _previewService is null ||
            _previewConfiguration is not { } configuration ||
            !configuration.Patterns.TryGetValue(
                primary.OriginalPath,
                out var pattern))
        {
            StatusMessage = "This reviewed row is not available for rematching.";
            return;
        }

        IsProcessing = true;
        try
        {
            var datasource = NormalizeDatasource(ActiveDatasource);
            var options = new MatchingOptions(
                mediaType: primary.MediaType,
                datasource: string.Equals(
                    datasource,
                    "auto",
                    StringComparison.OrdinalIgnoreCase)
                    ? null
                    : datasource)
            {
                DeferCompanionExpansion = true
            };
            FileOrganizationPlan rematch;
            if (_previewService is IOptionsRenamePreviewService operationPreview)
            {
                rematch = await operationPreview.PreviewPlanAsync(
                    new[] { primary.OriginalPath },
                    pattern,
                    configuration.RootFor(primary.OriginalPath),
                    GetSelectedRenameAction(),
                    options,
                    CancellationToken.None);
            }
            else if (_previewService is IDatasourceRenamePreviewService datasourcePreview &&
                     options.Datasource is not null)
            {
                rematch = await datasourcePreview.PreviewPlanAsync(
                    new[] { primary.OriginalPath },
                    pattern,
                    configuration.RootFor(primary.OriginalPath),
                    GetSelectedRenameAction(),
                    options.Datasource,
                    CancellationToken.None);
            }
            else
            {
                rematch = await _previewService.PreviewPlanAsync(
                    new[] { primary.OriginalPath },
                    pattern,
                    configuration.RootFor(primary.OriginalPath),
                    GetSelectedRenameAction(),
                    CancellationToken.None);
            }

            var replacement = rematch.Items.FirstOrDefault(item =>
                string.Equals(
                    item.OriginalPath,
                    primary.OriginalPath,
                    StringComparison.OrdinalIgnoreCase));
            if (replacement is null)
                throw new InvalidOperationException("The row rematch did not return the source file.");
            replacement = configuration.ResolveDestination(replacement);
            var (updatedPlan, resetPaths) = ReplaceReviewedUnit(
                _approvedPlan,
                primary,
                replacement);
            var validated = ValidatePlanSafety(updatedPlan);
            _approvedPlan = validated.Plan;
            RefreshPreviewRows(validated.Plan, resetPaths);
            StatusMessage =
                $"Rematched {Path.GetFileName(primary.OriginalPath)}. Review the updated unit before applying.";
            PublishPlanOutcome(validated.Plan, StatusMessage);
            NotifyReviewStateChanged();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Row rematch failed for {FilePath}", primary.OriginalPath);
            StatusMessage = $"Rematch failed: {ex.Message}";
            _notificationService?.ShowError(StatusMessage);
        }
        finally
        {
            IsProcessing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveReviewRowUp))]
    private void MoveReviewRowUp(FileItemViewModel? row) =>
        MoveReviewRow(row, -1);

    [RelayCommand(CanExecute = nameof(CanMoveReviewRowDown))]
    private void MoveReviewRowDown(FileItemViewModel? row) =>
        MoveReviewRow(row, 1);

    [RelayCommand(CanExecute = nameof(CanRemoveReviewRow))]
    private void RemoveReviewRow(FileItemViewModel? row)
    {
        if (row is not null &&
            TryResolveActionPath(row, out var originalPath))
        {
            RemoveFromList(new[] { originalPath });
        }
    }

#if !MEDIAMATH_TESTS
    [RelayCommand(CanExecute = nameof(CanRevealReviewRow))]
    private async Task RevealReviewRowAsync(FileItemViewModel? row)
    {
        if (row is null ||
            !TryResolveActionPath(row, out var originalPath, preferCurrent: true))
        {
            return;
        }

        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add($"/select,{originalPath}");
            using var process = System.Diagnostics.Process.Start(startInfo);
            if (process is null)
                throw new InvalidOperationException("Explorer did not start.");

            StatusMessage = $"Revealed {Path.GetFileName(originalPath)} in File Explorer.";
            await Task.CompletedTask;
        }
        catch (Exception ex) when (
            ex is InvalidOperationException
                or System.ComponentModel.Win32Exception
                or UnauthorizedAccessException
                or FileNotFoundException)
        {
            _logger.LogWarning(ex, "Could not reveal {FilePath}", originalPath);
            StatusMessage = $"Could not reveal {Path.GetFileName(originalPath)}.";
            _notificationService?.ShowError(StatusMessage);
        }
    }
#else
    [RelayCommand(CanExecute = nameof(CanRevealReviewRow))]
    private Task RevealReviewRowAsync(FileItemViewModel? row) =>
        Task.CompletedTask;
#endif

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

    private async Task RecoverMatchAsync(
        FileItemViewModel? row,
        bool providerIdOnly)
    {
        if (row is null ||
            !TryResolveRecoveryTarget(row, out var primary) ||
            _approvedPlan is null ||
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
        var previousStatus = StatusMessage;
        IsProcessing = true;

        try
        {
            var selection = await SelectMatchSelectionAsync(
                    primary.OriginalPath,
                    candidates,
                    primary.MediaType,
                    CancellationToken.None,
                    providerIdOnly)
                .ConfigureAwait(true);
            if (selection is null)
            {
                StatusMessage = previousStatus;
                return;
            }

            var exactPreview = await selectionPreview
                .PreviewSelectedAsync(
                    primary.OriginalPath,
                    selection.Selection,
                    pattern,
                    configuration.RootFor(primary.OriginalPath),
                    CancellationToken.None)
                .ConfigureAwait(true);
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
                _approvedPlan,
                primary,
                exactPreview);
            var allResetPaths = resetPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var propagatedCount = 0;
            if (selection.ApplySeriesChoice)
            {
                var targets = _approvedPlan.Items
                    .Where(item =>
                        !IsSameUnit(_approvedPlan, item, primary) &&
                        CanPropagateSeriesSelection(
                            _approvedPlan,
                            primary,
                            item,
                            selection.Selection,
                            exactPreview.Identity))
                    .ToList();
                foreach (var target in targets)
                {
                    if (!configuration.Patterns.TryGetValue(
                            target.OriginalPath,
                            out var targetPattern))
                    {
                        continue;
                    }

                    var propagated = await selectionPreview
                        .PreviewSelectedAsync(
                            target.OriginalPath,
                            selection.Selection,
                            targetPattern,
                            configuration.RootFor(target.OriginalPath),
                            CancellationToken.None)
                        .ConfigureAwait(true);
                    propagated = configuration.ResolveDestination(propagated);
                    if (!propagated.Success ||
                        propagated.Identity is null ||
                        string.IsNullOrWhiteSpace(propagated.NewPath))
                    {
                        continue;
                    }

                    var targetReplacement = ReplaceReviewedUnit(
                        updatedPlan,
                        target,
                        propagated);
                    updatedPlan = targetReplacement.Plan;
                    allResetPaths.UnionWith(targetReplacement.ResetPaths);
                    propagatedCount++;
                }
            }

            var validated = ValidatePlanSafety(updatedPlan);
            _approvedPlan = validated.Plan;
            RefreshPreviewRows(validated.Plan, allResetPaths);
            StatusMessage =
                propagatedCount > 0
                    ? $"Applied this series choice to {propagatedCount + 1} matching files. Review every updated unit before applying."
                    : providerIdOnly
                    ? $"Provider ID matched {Path.GetFileName(primary.OriginalPath)}. Review the updated unit before applying."
                    : $"Selected a match for {Path.GetFileName(primary.OriginalPath)}. Review the updated unit before applying.";
            PublishPlanOutcome(validated.Plan, StatusMessage);
            NotifyReviewStateChanged();
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Provider ID recovery failed for {FilePath}",
                primary.OriginalPath);
            StatusMessage = $"Provider ID preview failed: {ex.Message}";
            _notificationService?.ShowError(StatusMessage);
        }
        finally
        {
            IsProcessing = false;
        }
    }

    private bool CanChooseMatch(FileItemViewModel? row) =>
        row is not null &&
        !row.IsMatched &&
        !IsProcessing &&
        _previewService is IMatchSelectionPreviewService &&
        TryResolveRecoveryTarget(row, out var primary) &&
        primary.Candidates is { Count: > 0 };

    private bool CanEditReviewedMatch(FileItemViewModel? row) =>
        row is not null &&
        !row.IsCompleted &&
        !IsProcessing &&
        _approvedPlan is not null &&
        _previewService is IMatchSelectionPreviewService &&
        TryResolveRecoveryTarget(row, out var primary) &&
        (primary.Candidates is { Count: > 0 } ||
         primary.Identity is not null ||
         _matchingPipeline is IManualMatchSearchPipeline);

    private bool CanEditRowDestination(FileItemViewModel? row) =>
        row is not null &&
        !row.IsCompleted &&
        !IsProcessing &&
        _approvedPlan is not null &&
        TryResolveRecoveryTarget(row, out var primary) &&
        primary.Identity is not null;

    private bool CanRematchRow(FileItemViewModel? row) =>
        row is not null &&
        !row.IsCompleted &&
        !IsProcessing &&
        _approvedPlan is not null &&
        _previewService is not null &&
        TryResolveRecoveryTarget(row, out _);

    private bool CanMoveReviewRowUp(FileItemViewModel? row) =>
        CanMoveReviewRow(row, -1);

    private bool CanMoveReviewRowDown(FileItemViewModel? row) =>
        CanMoveReviewRow(row, 1);

    private bool CanRemoveReviewRow(FileItemViewModel? row) =>
        row is { IsCompleted: false } &&
        !IsProcessing &&
        TryResolveActionPath(row, out _);

    private bool CanRevealReviewRow(FileItemViewModel? row) =>
        row is not null &&
        TryResolveActionPath(row, out var originalPath, preferCurrent: true) &&
        !string.IsNullOrWhiteSpace(originalPath);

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

    private bool CanMoveReviewRow(FileItemViewModel? row, int offset)
    {
        if (row is null ||
            IsProcessing ||
            !TryResolveActionPath(row, out var originalPath))
        {
            return false;
        }

        var index = OriginalFiles
            .Select(file => file.FilePath)
            .ToList()
            .FindIndex(path => string.Equals(
                path,
                originalPath,
                StringComparison.OrdinalIgnoreCase));
        var target = index + offset;
        return index >= 0 && target >= 0 && target < OriginalFiles.Count;
    }

    private void MoveReviewRow(FileItemViewModel? row, int offset)
    {
        if (!CanMoveReviewRow(row, offset) ||
            row is null ||
            !TryResolveActionPath(row, out var originalPath))
        {
            return;
        }

        var index = OriginalFiles
            .ToList()
            .FindIndex(source => string.Equals(
                source.FilePath,
                originalPath,
                StringComparison.OrdinalIgnoreCase));
        OriginalFiles.Move(index, index + offset);
        SyncPairedReviewRows();
        if (_approvedPlan is not null)
        {
            var validated = ValidatePlanSafety(_approvedPlan);
            _approvedPlan = validated.Plan;
            RefreshPreviewRows(validated.Plan, new HashSet<string>());
        }
        StatusMessage =
            $"Moved {Path.GetFileName(originalPath)} {(offset < 0 ? "up" : "down")} in the review list.";
        NotifyReviewStateChanged();
    }

    private void RemoveFromList(IEnumerable<string> sourcePaths)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var requestedPaths = sourcePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToHashSet(comparer);
        if (requestedPaths.Count == 0)
            return;

        var removedUnitPaths = new HashSet<string>(comparer);
        if (_approvedPlan is not null)
        {
            foreach (var preview in _approvedPlan.Items.Where(item =>
                         requestedPaths.Contains(item.OriginalPath)))
            {
                removedUnitPaths.UnionWith(UnitPaths(_approvedPlan, preview));
            }
        }
        var removablePaths = requestedPaths
            .Concat(removedUnitPaths)
            .ToHashSet(comparer);
        var sources = OriginalFiles
            .Where(file => removablePaths.Contains(file.FilePath))
            .ToList();
        foreach (var source in sources)
            OriginalFiles.Remove(source);
        foreach (var matched in MatchedFiles
                     .Where(file =>
                         requestedPaths.Contains(file.FilePath) ||
                         removedUnitPaths.Contains(file.FilePath))
                     .ToList())
        {
            MatchedFiles.Remove(matched);
        }

        if (_approvedPlan is not null && removedUnitPaths.Count > 0)
        {
            var retained = _approvedPlan.Items
                .Where(item => !removedUnitPaths.Contains(item.OriginalPath))
                .ToList();
            if (retained.Count == 0)
            {
                InvalidateApprovedPlan();
            }
            else
            {
                var validated = ValidatePlanSafety(_approvedPlan with { Items = retained });
                _approvedPlan = validated.Plan;
                RefreshPreviewRows(validated.Plan, new HashSet<string>());
            }
        }

        if (OriginalFiles.Count == 0)
            ResetSourceSelectionIntent();
        UpdateStatusMessage();
        NotifyReviewStateChanged();
    }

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

    private bool TryResolveActionPath(
        FileItemViewModel row,
        out string originalPath,
        bool preferCurrent = false)
    {
        var source = OriginalFiles.FirstOrDefault(
            candidate => ReferenceEquals(candidate, row));
        if (source is not null)
        {
            originalPath = preferCurrent ? source.CurrentPath : source.FilePath;
            return !string.IsNullOrWhiteSpace(originalPath);
        }

        if (TryResolveRecoveryTarget(row, out var primary))
        {
            originalPath = primary.OriginalPath;
            return true;
        }

        originalPath = string.Empty;
        return !string.IsNullOrWhiteSpace(originalPath);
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

    private void RefreshPreviewRows(
        FileOrganizationPlan plan,
        IReadOnlySet<string> resetPaths)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var existing = MatchedFiles.ToDictionary(
            item => item.FilePath,
            comparer);
        var orderedRows = new List<FileItemViewModel>(plan.Items.Count);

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
                resetSelection: resetPaths.Contains(preview.OriginalPath),
                action: plan.Action);
            orderedRows.Add(row);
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

        if (string.IsNullOrWhiteSpace(fileName) ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            string.IsNullOrWhiteSpace(folder) ||
            !Path.IsPathFullyQualified(folder))
        {
            var failed = MarkUnitFailed(
                _approvedPlan,
                primary,
                "The edited destination is invalid.");
            _approvedPlan = failed;
            RefreshPreviewRows(failed, UnitPaths(failed, primary));
            StatusMessage = "The edited destination is invalid. Resolve the conflict before applying.";
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return false;
        }

        var replacement = primary with
        {
            NewPath = Path.Combine(folder, fileName),
            Success = true,
            Warnings = RemoveSafetyWarnings(primary.Warnings)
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
            else if (!TryValidateDestination(
                plan.OutputRoot,
                item.NewPath!,
                out var error))
                errors[item.OriginalPath] = error;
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
                    item.NewPath!))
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
    private Task MatchWithDatasourceAsync(string? datasource)
    {
        var originalDatasource = datasource ?? "auto";
        var menuItem = _datasourceCatalog.Get(originalDatasource);
        if (menuItem.SelectionValue != "auto" && !menuItem.IsConfigured)
        {
            StatusMessage = menuItem.Text;
            _notificationService?.ShowWarning(StatusMessage);
            if (menuItem.SettingsSection is not null)
                _navigationService?.NavigateTo("settings", menuItem.SettingsSection);
            return Task.CompletedTask;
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

        ActiveDatasource = normalizedDatasource;
        var (category, label) = CategorizeDatasource(normalizedDatasource);
        ActiveMatchMode = category;
        ActiveDatasourceLabel = label;
        InvalidateApprovedPlan();
        MatchedFiles.Clear();
        if (string.IsNullOrEmpty(PresetDatasourceWarning))
            StatusMessage = $"Datasource: {label}. Choose Match to create an apply-ready preview.";
        return Task.CompletedTask;
    }

#if !MEDIAMATH_TESTS
    /// <summary>
    /// Opens the standalone expression sandbox and optionally saves to Settings.
    /// </summary>
    [RelayCommand]
    private Task EditFormatAsync() => EditFormatCoreAsync(invokingFilePath: null);

    [RelayCommand]
    private Task EditFormatForRowAsync(FileItemViewModel? row)
    {
        var invokingFilePath = row is not null &&
                               TryResolveActionPath(row, out var originalPath)
            ? originalPath
            : row?.FilePath;
        return EditFormatCoreAsync(invokingFilePath);
    }

    private async Task EditFormatCoreAsync(string? invokingFilePath)
    {
        try
        {
            var expressionEngine = App.GetService<Core.Expressions.IExpressionEngine>();
            var dialog = new ExpressionEditorDialog(
                expressionEngine,
                SelectedPreset?.RenamePattern,
                invokingFilePath: invokingFilePath);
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

    private async Task ExecuteApprovedPlanAsync(bool testPlan)
    {
        if (!CanApplyRenames) return;

        if (_batchService is null)
        {
            StatusMessage = "Batch service not available.";
            return;
        }

        var selectedPaths = MatchedFiles
            .Where(file => file.IsSelected && file.IsReadyPreview)
            .Select(file => file.FilePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedUnitPaths = CompanionPlanBuilder.SelectUnits(
                _approvedPlan!.Items,
                selectedPaths)
            .Select(item => item.OriginalPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var validation = ValidatePlanSafety(_approvedPlan!);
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

        IsProcessing = true;
        BatchProgress.IsRunning = true;
        _batchCts = new CancellationTokenSource();

        var approvedPlan = _approvedPlan! with
        {
            Action = testPlan ? RenameAction.Test : _approvedPlan.Action,
            Items = CompanionPlanBuilder.SelectUnits(
                _approvedPlan.Items,
                selectedPaths)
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
            IsProcessing = false;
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
            StatusMessage = "Nothing from the current completed batch can be undone.";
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
            _logger.LogError(ex, "Undo failed");
            StatusMessage = $"Undo error: {ex.Message}";
            CanUndo = false;
            return;
        }

        if (session is null)
        {
            StatusMessage = "The completed batch is no longer safely undoable.";
            CanUndo = false;
            return;
        }

        if (!await (ConfirmUndoSessionOverride ?? _confirmUndoSession)(session))
            return;

        IsProcessing = true;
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
                ? $"Reverted {result.SucceededCount} operation(s)."
                : $"Reverted {result.SucceededCount} operation(s); {result.NotUndoneCount} not undone.";
            if (result.NotUndoneCount == 0)
                _notificationService?.ShowSuccess(StatusMessage);
            else
                _notificationService?.ShowWarning(StatusMessage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Undo failed");
            StatusMessage = $"Undo error: {ex.Message}";
        }
        finally
        {
            IsProcessing = false;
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

        OriginalFiles.Clear();
        MatchedFiles.Clear();
        ResetSourceSelectionIntent();
        IsProcessing = true;
        IsScanning = true;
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
            IsProcessing = false;
            IsScanning = false;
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

        var sortedPaths = MatchedFiles
            .OrderBy(file => file.NewFileName, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.FilePath)
            .ToArray();
        var rank = sortedPaths
            .Select((path, index) => (path, index))
            .ToDictionary(entry => entry.path, entry => entry.index, StringComparer.OrdinalIgnoreCase);
        var sorted = OriginalFiles
            .OrderBy(file => rank.TryGetValue(file.FilePath, out var index) ? index : int.MaxValue)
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
        var reviews = MatchedFiles
            .Where(file => !string.IsNullOrWhiteSpace(file.FilePath))
            .ToDictionary(file => file.ReviewSourcePath, comparer);
        var pairedPaths = new HashSet<string>(comparer);
        var desired = new List<(string Key, FileItemViewModel? Source, FileItemViewModel? Review)>();

        foreach (var source in OriginalFiles)
        {
            var key = source.FilePath;
            pairedPaths.Add(key);
            desired.Add((
                key,
                source,
                reviews.GetValueOrDefault(key)));
        }

        foreach (var review in MatchedFiles)
        {
            if (pairedPaths.Add(review.ReviewSourcePath))
                desired.Add((review.ReviewSourcePath, null, review));
        }

        var existing = PairedReviewRows.ToDictionary(row => row.Key, comparer);
        for (var index = 0; index < desired.Count; index++)
        {
            var item = desired[index];
            if (!existing.TryGetValue(item.Key, out var paired))
            {
                paired = new PairedReviewItemViewModel(item.Source, item.Review);
                existing[item.Key] = paired;
            }
            else
            {
                paired.Update(item.Source, item.Review);
            }

            if (index < PairedReviewRows.Count && ReferenceEquals(PairedReviewRows[index], paired))
            {
                paired.UpdatePosition(index, desired.Count);
                continue;
            }
            var currentIndex = PairedReviewRows.IndexOf(paired);
            if (currentIndex < 0)
                PairedReviewRows.Insert(index, paired);
            else if (currentIndex != index)
                PairedReviewRows.Move(currentIndex, index);
            paired.UpdatePosition(index, desired.Count);
        }

        while (PairedReviewRows.Count > desired.Count)
        {
            var removed = PairedReviewRows[^1];
            PairedReviewRows.RemoveAt(PairedReviewRows.Count - 1);
            removed.Update(null, null);
        }

        for (var index = 0; index < PairedReviewRows.Count; index++)
            PairedReviewRows[index].UpdatePosition(index, PairedReviewRows.Count);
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
        foreach (var row in MatchedFiles.Where(row => row.IsPendingPreview).ToList())
            MatchedFiles.Remove(row);
        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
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
    public void AddFiles(IEnumerable<string> filePaths)
    {
        InvalidateApprovedPlan();
        var wasEmpty = OriginalFiles.Count == 0;
        var addedAny = false;
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var existingPaths = OriginalFiles
            .Select(file => file.FilePath)
            .ToHashSet(comparer);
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
            if (!existingPaths.Add(fileInfo.FullName)) continue;

            var item = new FileItemViewModel
            {
                OriginalFileName = fileInfo.Name,
                NewFileName = fileInfo.Name,
                FilePath = fileInfo.FullName,
                FileExtension = fileInfo.Extension.TrimStart('.').ToLowerInvariant(),
                OriginalFolder = fileInfo.DirectoryName ?? string.Empty,
                MediaType = GetMediaType(fileInfo.Extension),
                MatchConfidence = 0
            };

            OriginalFiles.Add(item);
            addedAny = true;
        }

        if (wasEmpty && addedAny)
            ResetSourceSelectionIntent();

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
            IsProcessing = true;
            IsScanning = true;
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
            AddFiles(discoveredPaths);

            if (OriginalFiles.Count == beforeCount)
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

            if (Interlocked.Decrement(ref _pendingDropBatches) == 0)
            {
                if (string.IsNullOrEmpty(terminalStatus))
                    UpdateStatusMessage();
                else
                    StatusMessage = terminalStatus;
                IsProcessing = false;
                IsScanning = false;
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
        InvalidateApprovedPlan();
        var options = ProductionWorkflowSettings.CreateFilterOptions(
            folderPath,
            SelectedPreset,
            includeSubtitles: true,
            includeSidecars: false);

        await Task.Run(() =>
        {
            foreach (var filePath in _mediaFileDiscovery.Scan(
                         folderPath,
                         recursive: true,
                         options))
            {
                var file = new FileInfo(filePath);
                var item = new FileItemViewModel
                {
                    OriginalFileName = file.Name,
                    NewFileName = file.Name,
                    FilePath = file.FullName,
                    FileExtension = file.Extension.TrimStart('.').ToLowerInvariant(),
                    OriginalFolder = file.DirectoryName ?? string.Empty,
                    MediaType = GetMediaType(file.Extension),
                    MatchConfidence = 0
                };

                Enqueue(() => OriginalFiles.Add(item));
            }
        });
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

    private sealed record ReviewedMatchSelection(
        MatchSelection Selection,
        bool ApplySeriesChoice);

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
                SelectedPreset?.RenamePattern,
                SelectedPreset),
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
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

        if (!string.IsNullOrWhiteSpace(SelectedPreset?.OutputFolder))
            outputRoots = [SelectedPreset.OutputFolder];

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
            PlaceholderText = "New file name",
            SelectionStart = 0,
            SelectionLength = Path.GetFileNameWithoutExtension(
                row.PreviewDestinationFileName).Length
        };
        AutomationProperties.SetName(textBox, "New destination filename");
        AutomationProperties.SetAutomationId(textBox, "DestinationFileNameInput");
        var dialog = new ContentDialog
        {
            Title = "Edit destination filename",
            Content = textBox,
            PrimaryButtonText = "Update",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary
            ? textBox.Text
            : null;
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
            Title = "Revert this session?",
            Content = $"Revert {session.FileCount} operation(s) from {session.FormattedTimestamp}? Files from other history sessions will not be changed.",
            PrimaryButtonText = "Revert",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>
    /// Shows the match selection dialog when opportunistic matching returns candidates.
    /// </summary>
    public async Task<MatchSelection?> ShowMatchSelectionDialogAsync(
        string fileName,
        IEnumerable<MatchSuggestion> suggestions,
        MediaType mediaType,
        bool providerIdOnly = false)
    {
        var reviewed = await ShowReviewedMatchSelectionDialogAsync(
            fileName,
            suggestions,
            mediaType,
            providerIdOnly);
        return reviewed?.Selection;
    }

    private async Task<ReviewedMatchSelection?> ShowReviewedMatchSelectionDialogAsync(
        string filePath,
        IEnumerable<MatchSuggestion> suggestions,
        MediaType mediaType,
        bool providerIdOnly = false)
    {
        var vm = new MatchSelectionViewModel();
        vm.LoadSuggestions(
            Path.GetFileName(filePath),
            suggestions,
            mediaType,
            GetExactIdProviderNames(),
            providerIdOnly);
        if (!providerIdOnly &&
            _matchingPipeline is IManualMatchSearchPipeline manualSearch)
        {
            vm.ConfigureManualSearch(
                (_, query, cancellationToken) =>
                    manualSearch.SearchByTitleAsync(
                        filePath,
                        query,
                        cancellationToken),
                exception => _logger.LogWarning(
                    exception,
                    "Manual title search failed for {FilePath}",
                    filePath));
        }

        var dialog = new MatchSelectionDialog(vm);

        var result = await GetDialogService().ShowAsync(dialog);
        return (result == ContentDialogResult.Primary ||
                dialog.WasConfirmedByDoubleTap) &&
               vm.SelectedSelection is { } selection
            ? new ReviewedMatchSelection(selection, vm.ApplySeriesChoice)
            : null;
    }
#endif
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
        OnPropertyChanged(nameof(FileCountDisplay));
    }

    private void InvalidateApprovedPlan(
        bool preserveCompletedApplication = false,
        RenameAction? failedAction = null)
    {
        var stateChanged =
            _approvedPlan is not null ||
            _hasCompletedApplication != preserveCompletedApplication ||
            _failedAction != failedAction;
        _approvedPlan = null;
        _previewConfiguration = null;
        _hasCompletedApplication = preserveCompletedApplication;
        _failedAction = failedAction;
        if (!stateChanged) return;
        NotifyReviewStateChanged();
    }

    private void NotifyReviewStateChanged()
    {
        OnPropertyChanged(nameof(HasSelectableReviewedFiles));
        SelectAllReviewedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyRenames));
        OnPropertyChanged(nameof(CanMatchFiles));
        OnPropertyChanged(nameof(WorkflowStepTitle));
        OnPropertyChanged(nameof(CompactWorkflowTitle));
        OnPropertyChanged(nameof(WorkflowGuidance));
        OnPropertyChanged(nameof(WorkflowSeverity));
        MatchCommand.NotifyCanExecuteChanged();
        ChooseMatchCommand.NotifyCanExecuteChanged();
        EditMatchCommand.NotifyCanExecuteChanged();
        MatchByProviderIdCommand.NotifyCanExecuteChanged();
        MatchWithDatasourceCommand.NotifyCanExecuteChanged();
        EditDestinationFileNameCommand.NotifyCanExecuteChanged();
        EditReviewDestinationCommand.NotifyCanExecuteChanged();
        ChooseDestinationFolderCommand.NotifyCanExecuteChanged();
        SkipReviewedUnitCommand.NotifyCanExecuteChanged();
        RematchRowCommand.NotifyCanExecuteChanged();
        MoveReviewRowUpCommand.NotifyCanExecuteChanged();
        MoveReviewRowDownCommand.NotifyCanExecuteChanged();
        RemoveReviewRowCommand.NotifyCanExecuteChanged();
        RevealReviewRowCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        TestPlanCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasCompletedBatch));
        OnPropertyChanged(nameof(CanClearCompleted));
        OnPropertyChanged(nameof(CanOpenCompletedFolder));
        OnPropertyChanged(nameof(CompletedBatchSummary));
        OnPropertyChanged(nameof(CompletedBatchId));
        ClearCompletedCommand.NotifyCanExecuteChanged();
        OpenCompletedFolderCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Loads presets from persisted settings into the Presets collection.</summary>
    public async Task LoadPresetsAsync()
    {
        if (_settingsRepository is null) return;

        try
        {
            var settings = await _settingsRepository.LoadAsync();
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
            return registered.DisplayName;

        var fallback = _datasourceCatalog.Get(datasource);
        if (fallback.SelectionValue == "auto")
            return datasource;

        var suffix = fallback.Label.IndexOf(" (", StringComparison.Ordinal);
        return suffix < 0 ? fallback.Label : fallback.Label[..suffix];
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
                new InvalidOperationException("Could not enqueue batch progress update."));
        }

        return completion.Task;
#endif
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
