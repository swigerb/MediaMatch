using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Threading.Channels;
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
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
#if !MEDIAMATH_TESTS
using Microsoft.UI.Xaml;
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

/// <summary>Row-menu availability, computed from the same rules as the row commands.</summary>
internal readonly record struct RowActionAvailability(
    bool EditMatch,
    bool EditDestination,
    bool Rematch,
    bool MoveUp,
    bool MoveDown,
    bool Reveal,
    bool Remove);

/// <summary>Which reviewed rows the Rename list shows. Filters never change selection or Apply scope.</summary>
public enum ReviewRowFilter
{
    All,
    Ready,
    NeedsReview
}

/// <summary>
/// One snapshot of the reviewed plan. The banner, Apply (N), status bar and review filters all read it,
/// so their counts cannot disagree.
/// </summary>
public readonly record struct HomeApplyScope(
    int Checked,
    int ValidUnchecked,
    int Conflicts,
    int OtherNeedsReview,
    int Skipped,
    int AlreadyOrganized,
    int Completed)
{
    internal const string Separator = " · ";

    /// <summary>Gets the valid pending rows, checked or not.</summary>
    public int Ready => Checked + ValidUnchecked;

    /// <summary>Gets the unresolved rows, including destination conflicts.</summary>
    public int NeedsReview => Conflicts + OtherNeedsReview;

    public static HomeApplyScope From(IEnumerable<FileItemViewModel> rows)
    {
        int isChecked = 0, validUnchecked = 0, conflicts = 0, otherNeedsReview = 0;
        int skipped = 0, alreadyOrganized = 0, completed = 0;
        foreach (var row in rows)
        {
            if (row.IsCompleted)
                completed++;
            else if (row.IsReadyPreview && row.IsSelected)
                isChecked++;
            else if (row.IsReadyPreview)
                validUnchecked++;
            else if (row.NeedsReview && row.IsConflict)
                conflicts++;
            else if (row.NeedsReview)
                otherNeedsReview++;
            else if (row.IsSkipped)
                skipped++;
            else if (row.IsAlreadyOrganized)
                alreadyOrganized++;
        }

        return new(isChecked, validUnchecked, conflicts, otherNeedsReview, skipped, alreadyOrganized, completed);
    }

    /// <summary>Describes the checked rows Apply will use, then every excluded group that is present.</summary>
    public string Describe(RenameAction action)
    {
        var parts = new List<string>(7) { DescribeReady(action, Checked) };
        if (ValidUnchecked > 0)
            parts.Add(UiText.Format("HomeScopeValidUnchecked", ValidUnchecked));
        if (Conflicts > 0)
            parts.Add(Conflicts == 1
                ? UiText.Get("HomeScopeConflictOne")
                : UiText.Format("HomeScopeConflictMany", Conflicts));
        if (OtherNeedsReview > 0)
            parts.Add(OtherNeedsReview == 1
                ? UiText.Get("HomeScopeReviewOne")
                : UiText.Format("HomeScopeReviewMany", OtherNeedsReview));
        if (Skipped > 0)
            parts.Add(UiText.Format("HomeScopeSkipped", Skipped));
        if (AlreadyOrganized > 0)
            parts.Add(UiText.Format("HomeScopeOrganized", AlreadyOrganized));
        if (Completed > 0)
            parts.Add(UiText.Format("HomeScopeCompleted", Completed));
        return string.Join(Separator, parts);
    }

    private static string DescribeReady(RenameAction action, int count) => (action, count) switch
    {
        (RenameAction.Move, 1) => UiText.Get("HomeScopeReadyMoveOne"),
        (RenameAction.Move, _) => UiText.Format("HomeScopeReadyMoveMany", count),
        (RenameAction.Copy, 1) => UiText.Get("HomeScopeReadyCopyOne"),
        (RenameAction.Copy, _) => UiText.Format("HomeScopeReadyCopyMany", count),
        (RenameAction.Hardlink, 1) => UiText.Get("HomeScopeReadyHardlinkOne"),
        (RenameAction.Hardlink, _) => UiText.Format("HomeScopeReadyHardlinkMany", count),
        (RenameAction.Symlink, 1) => UiText.Get("HomeScopeReadySymlinkOne"),
        (RenameAction.Symlink, _) => UiText.Format("HomeScopeReadySymlinkMany", count),
        (_, 1) => UiText.Get("HomeScopeReadyApplyOne"),
        _ => UiText.Format("HomeScopeReadyApplyMany", count)
    };
}

/// <summary>Pure presentation rules for the Home matching workflow.</summary>
public static class HomeWorkflowState
{
    public const double SafeInitialSelectionConfidence = 0.85;

    public static string UnavailableActionMessage => UiText.Get("HomeUnavailableActionMessage");

    public static bool CanMatch(int fileCount, bool isProcessing) =>
        fileCount > 0 && !isProcessing;

    // A safe naming adjustment is an informational note that never blocks Apply,
    // so only a blocking warning keeps a clean match from being checked.
    public static bool IsSafeForInitialSelection(FileOrganizationResult result) =>
        result.Success &&
        result.Identity is not null &&
        result.MatchConfidence >= SafeInitialSelectionConfidence &&
        SafeNamingAdjustment.FirstBlockingWarning(result.Warnings) is null;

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
        UiText.Format("HomeTestPlanResult",
            validCount == 1 ? UiText.Get("HomeOneValidRow") : UiText.Format("HomeValidRows", validCount),
            failedCount == 1 ? UiText.Get("HomeOneFailedRow") : UiText.Format("HomeFailedRows", failedCount));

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
        int matchChoiceCount = 0,
        string? applyScopeSummary = null,
        bool isAwaitingMatchSelection = false)
    {
        // The open dialog owns the next step, so the page behind it must not claim to be working.
        if (isAwaitingMatchSelection)
            return (UiText.Get("HomeWaitingTitle"), UiText.Get("HomeWaitingHint"));

        if (isProcessing)
            return (UiText.Get("HomeWorkingTitle"), UiText.Get("HomeWorkingHint"));

        if (fileCount == 0)
            return (UiText.Get("HomeAddFilesStep"), UiText.Get("HomeAddFilesHint"));

        if (!canMatchFiles)
        {
            if (hasCompletedApplication && !hasApprovedPlan)
                return (UiText.Get("HomeSelectSourceTitle"), UiText.Get("HomeSelectAfterApplyHint"));

            return (UiText.Get("HomeSelectSourceTitle"), UiText.Get("HomeSelectSourceHint"));
        }

        if (hasFailedApplication && !hasApprovedPlan)
            return (failedTestPlan ? UiText.Get("HomeTestFailedTitle") : UiText.Get("HomeApplyFailedTitle"),
                UiText.Get("HomeResolveAffectedHint"));

        if (hasApprovedPlan &&
            matchedCount == 0 &&
            needsReviewCount == 0 &&
            alreadyOrganizedCount > 0)
        {
            return (UiText.Get("HomeOrganizedTitle"), UiText.Get("HomeOrganizedHint"));
        }

        if (isActionAvailable && hasApprovedPlan &&
            NeedsOnlyMatchChoices(matchedCount, needsReviewCount, matchChoiceCount))
            return (matchChoiceCount == 1 ? UiText.Get("HomeOneNeedsMatch") : UiText.Format("HomeFilesNeedMatch", matchChoiceCount),
                UiText.Get("HomeChooseMatchHint"));

        if (matchedCount == 0 && hasApprovedPlan)
            return (UiText.Get("HomeNoMatchesTitle"), WithScope(UiText.Get("HomeNoMatchesHint")));

        if (matchedCount == 0)
            return (UiText.Get("HomeMatchStep"),
                hasExplicitSourceSelection
                    ? UiText.Get("HomeMatchHint")
                    : GetMatchAllGuidance(fileCount));

        if (!isActionAvailable)
            return (UiText.Get("HomeUnavailableActionTitle"), UnavailableActionMessage);

        if (hasCompletedApplication && !hasApprovedPlan)
            return (UiText.Get("HomeCompletedTitle"), UiText.Get("HomeCompletedHint"));

        if (!hasApprovedPlan)
            return (UiText.Get("HomePreviewRequiredTitle"), UiText.Get("HomePreviewRequiredHint"));

        if (matchedCount > 0 && needsReviewCount > 0)
            return (UiText.Get("HomeReviewRequiredTitle"), WithScope(UiText.Get("HomeReviewRequiredHint")));

        if (selectedReviewedFileCount == 0)
            return (UiText.Get("HomeReviewStep"), WithScope(UiText.Get("HomeReviewHint")));

        return (UiText.Get("HomeApplyStep"), WithScope(UiText.Get("HomeApplyExactPlanHint")));

        // The same summary is shown by the status bar, so the banner and footer always agree.
        string WithScope(string hint) => string.IsNullOrEmpty(applyScopeSummary)
            ? hint
            : UiText.Format("HomeScopeGuidance", applyScopeSummary, hint);
    }

    public static string GetMatchAllGuidance(int fileCount) =>
        HomeWorkflowState.FormatMatchAllGuidance(fileCount, UiText.Get);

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
    private const string UnitConflictWarning = "The reviewed unit has a destination conflict.";
    private const string UnitNotValidatedWarning = "The reviewed unit could not be validated.";
    private const string MissingSourcePrefix = "Reviewed source is missing: ";
    private readonly IBatchOperationService? _batchService;
    private readonly IUndoService? _undoService;
    private readonly IRenameAuditLog? _auditLog;
    private readonly PostProcessPipeline? _postProcessPipeline;
    private readonly IMediaServerRefresher? _mediaServerRefresher;
    private readonly IMatchingPipeline? _matchingPipeline;
    private readonly IRenamePreviewService? _previewService;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private readonly ISettingsRepository? _settingsRepository;
    private readonly IMatchSuggestionService? _matchSuggestionService;
    private bool _isSuggestionServiceReady;
    private readonly INavigationService? _navigationService;
    private readonly DatasourceMenuCatalog _datasourceCatalog;
    private readonly MediaFileDiscovery _mediaFileDiscovery;
    private readonly IRenameRequestPlanner _workflowSettings;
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
#if MEDIAMATH_TESTS
    // The test driving this view model owns its emulated UI thread. Work that the
    // app marshals to DispatcherQueue waits here until that test pumps it.
    private readonly Queue<Action> _testUiWork = new();
    private TaskCompletionSource _testUiWorkQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
#endif
    private NotificationService? _notificationService;
    private Operation? _operation;
    private int _transitionDepth;
    private bool _discardPendingRows;
    private Review? _review;
    private bool _hasCompletedApplication;
    private RenameAction? _failedAction;
    private bool _hasExplicitSourceSelection;
    private bool _sourceSelectionEdited;
    private bool _updatingSourceSelection;
    private PendingHandoff? _handoff;
    private int _inputVersion;
    private HashSet<FileItemViewModel>? _pendingReviewExclusions;
    private int _reviewSelectionVersion;
    private int _pendingDropBatches;
    private bool _autoMatchAfterDropBatch;
    private PresetDefinitionSettings? _selectedPreset;
    private Guid? _completedBatchId;
    private string _completedOutputRoot = string.Empty;

    /// <summary>Folders the person added. Cleanup stays below them and never removes them.</summary>
    private readonly HashSet<string> _sourceFolders =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private int _completedItemCount;

    private enum Work { Preview, Episodes, Conflict, Handoff, Scan, Drop, Batch, Undo }

    // Only the installed operation can publish or release busy. Replacement transfers
    // ownership before requesting cancellation, including synchronous token callbacks.
    private sealed class Operation(HomeViewModel home, Work kind) : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        public Work Kind { get; } = kind;
        public bool IsPreview => Kind is Work.Preview or Work.Episodes or Work.Conflict;
        public bool IsCurrent => ReferenceEquals(home._operation, this);
        public CancellationToken Token => _cancellation.Token;

        public void Cancel()
        {
            try
            {
                _cancellation.Cancel();
            }
            catch (AggregateException ex)
            {
                home._logger.LogWarning(ex, "A cancellation callback failed for {Operation}", Kind);
            }
        }

        public void Dispose()
        {
            _cancellation.Dispose();
            if (!IsCurrent) return;
            using var transition = new Transition(home);
            home._operation = null;
        }
    }

    // PropertyChanged and CanExecuteChanged are synchronous. Keep command entry closed
    // across an entire input change (including bulk selection and the falling busy edge).
    // Never hold a transition across an await.
    private readonly struct Transition : IDisposable
    {
        private readonly HomeViewModel _home;

        public Transition(HomeViewModel home)
        {
            _home = home;
            home._transitionDepth++;
        }

        public void Dispose()
        {
            try
            {
                if (_home._transitionDepth != 1) return;
                // A selection change can arrive from inside a collection notification.
                // Finish that notification before removing any partially published rows.
                _home.FlushDiscardedRows();
                if (_home._operation is null && _home.IsProcessing)
                {
                    _home.IsProcessing = false;
                    // An idle observer may itself change a source checkbox.
                    _home.FlushDiscardedRows();
                }
            }
            finally
            {
                _home._transitionDepth--;
            }
        }
    }

    private bool CanStart => _transitionDepth == 0 && _operation is null && !IsProcessing;

    // Only preview work can be superseded by editing the input. A panel
    // handoff can populate its own selection, but is not an interactive edit.
    public bool CanEditInput => !IsScanning &&
        (_operation?.IsPreview == true || _operation is null && !IsProcessing);
    internal bool CanReplaceInput => _transitionDepth == 0 && CanEditInput;
    internal bool CanSendEpisodes => CanReplaceInput && _operation?.Kind != Work.Episodes;
    internal bool CanAcceptDrop => _operation?.Kind == Work.Drop ||
        CanEditInput && (_transitionDepth == 0 || _operation?.IsPreview == true);

    // A native storage read may outlive a change of input or an exclusive
    // operation. Other drops are additive and share the same admission.
    internal int InputVersion => _inputVersion;

    private sealed class PendingHandoff(int version)
    {
        public int Version { get; } = version;
        public List<FileItemViewModel> Additions { get; } = [];
        public Dictionary<FileItemViewModel, bool> OriginalChecks { get; } = [];
        public bool Preparing { get; set; } = true;
        public bool CanClearSelection { get; set; }
        public FileItemViewModel? Publishing { get; set; }
        public FileItemViewModel? Selecting { get; set; }
    }

    internal bool TryReplaceInput(IReadOnlySet<string> requested, Action prepare, Func<int, string> select)
    {
        if (!CanReplaceInput) return false;
        using var transition = new Transition(this);
        var pending = new PendingHandoff(_inputVersion);
        var interruptedPreview = _operation?.IsPreview == true;
        var statusBeforeHandoff = StatusMessage;
        using var operation = BeginOperation(Work.Handoff);
        var wasExplicit = _hasExplicitSourceSelection;
        var wasEdited = _sourceSelectionEdited;
        _handoff = pending;
        var committed = false;
        try
        {
            // Prepare all new rows off-collection. FileCount observers can still
            // remove a file while the provisional rows are being published.
            prepare();
            pending.Preparing = false;
            if (!requested.IsSubsetOf(OriginalFiles.Concat(pending.Additions).Select(row => row.FilePath)) ||
                !Available()) return false;
            foreach (var row in pending.Additions)
            {
                if (_inputVersion != pending.Version || !File.Exists(row.FilePath)) return false;
                pending.Publishing = row;
                OriginalFiles.Add(row);
            }
            pending.Publishing = null;
            if (!Available()) return false;

            pending.CanClearSelection = true;
            var status = select(pending.Additions.Count);
            if (!requested.SetEquals(OriginalFiles.Where(row => row.IsSelected).Select(row => row.FilePath)) ||
                !Available()) return false;

            committed = true;
            _handoff = null;
            _inputVersion++;
            _discardPendingRows |= _review is not null;
            InvalidateApprovedPlan();
            _notificationService?.Clear();
            StatusMessage = status;
            return true;
        }
        finally
        {
            if (!committed)
            {
                foreach (var row in pending.Additions)
                {
                    pending.Publishing = row;
                    OriginalFiles.Remove(row);
                }
                pending.Publishing = null;
                // Undo only our writes. An independent edit removes its row from
                // this set and revokes the review, even if the value changes back.
                foreach (var row in OriginalFiles.ToArray())
                {
                    if (!pending.OriginalChecks.TryGetValue(row, out var selected)) continue;
                    pending.Selecting = row;
                    row.IsSelected = selected;
                }
                if (pending.Version == _inputVersion)
                {
                    _hasExplicitSourceSelection = wasExplicit;
                    _sourceSelectionEdited = wasEdited;
                }
            }
            _handoff = null;
            // A selection edit can change the input version without replacing the cancelled preview's status.
            if (!committed && interruptedPreview && operation.IsCurrent &&
                ReferenceEquals(StatusMessage, statusBeforeHandoff))
                UpdateStatusMessage();
        }

        bool Available() => pending.Version == _inputVersion && requested.All(File.Exists);
    }

    // Authorize one write at a time. The source handler consumes it before
    // notifying observers, so even a change-and-restore is an independent edit.
    internal void ApplyHandoffSelection(Action<FileItemViewModel> select)
    {
        if (_handoff is not { } pending) return;
        foreach (var row in OriginalFiles.ToArray())
        {
            if (pending.Version != _inputVersion) break;
            pending.OriginalChecks.TryAdd(row, row.IsSelected);
            pending.Selecting = row;
            select(row);
        }
        pending.Selecting = null;
    }

    private Operation BeginOperation(Work kind)
    {
        using var transition = new Transition(this);
        var previous = _operation;
        var operation = new Operation(this, kind);
        _operation = operation;
        if (kind is Work.Scan or Work.Batch or Work.Undo)
            _inputVersion++;
        if (previous?.IsPreview == true)
            LastCancelledMatchPath = null;
        if (previous?.Kind == Work.Conflict)
            BatchProgress.IsRunning = false;
        SetMatchPrompt(null);
        IsProcessing = true;
        if (previous?.IsPreview == true && !operation.IsPreview)
            NotifyInputAvailabilityChanged(); // Ownership changed without a busy edge.
        previous?.Cancel();
        if (kind == Work.Scan || kind is Work.Drop or Work.Handoff && previous?.IsPreview == true)
        {
            _discardPendingRows |= _review is not null || previous?.IsPreview == true;
            InvalidateApprovedPlan();
            _notificationService?.Clear();
        }
        return operation;
    }

    // One snapshot survives from request through approval, including implicit "all".
    // Any input edit revokes the owner and review permanently, even on A -> B -> A.
    private sealed class PreviewInput(HomeViewModel home)
    {
        private readonly bool _explicit = home._hasExplicitSourceSelection;
        private readonly Dictionary<FileItemViewModel, (string Path, bool Selected)> _sources =
            home.OriginalFiles.ToDictionary(row => row, row => (row.FilePath, row.IsSelected));

        public RenameAction Action { get; } = home.GetSelectedRenameAction();
        public PresetDefinitionSettings? Preset { get; } = home.SelectedPreset;
        public string Datasource { get; } = home.ActiveDatasource;
        public IEnumerable<string> Paths => _sources.Values
            .Where(row => !_explicit || row.Selected)
            .Select(row => row.Path);

        public bool Matches(HomeViewModel current) =>
            Action == current.GetSelectedRenameAction() &&
            ReferenceEquals(Preset, current.SelectedPreset) &&
            Datasource == current.ActiveDatasource &&
            _explicit == current._hasExplicitSourceSelection &&
            _sources.Count == current.OriginalFiles.Count &&
            current.OriginalFiles.All(row =>
                _sources.TryGetValue(row, out var captured) &&
                captured == (row.FilePath, row.IsSelected));
    }

    private sealed record Review(
        PreviewInput Input,
        PreviewConfiguration Configuration,
        FileOrganizationPlan Plan,
        EpisodeAlignment? Alignment = null);

    private bool HasCurrentReview =>
        _review is { } review &&
        review.Input.Matches(this) &&
        review.Plan.Items.Count == MatchedFiles.Count &&
        review.Plan.Items.Select(item => (item.OriginalPath, item.UnitId))
            .SequenceEqual(MatchedFiles.Select(row => (row.FilePath, row.UnitId)));

    // A checked companion is not authority to add an unchecked (or no longer
    // ready) member. Check the same invariant at command enablement and dispatch.
    private bool HasExactReviewSelection(FileOrganizationPlan plan)
    {
        var units = new Dictionary<Guid, bool>();
        for (var index = 0; index < plan.Items.Count; index++)
        {
            var item = plan.Items[index];
            var row = MatchedFiles[index];
            // Only the reviewed paths and transfer action can prove a no-op.
            // It must still match its published row, but isn't part of dispatch.
            if (item.Identity is not null && FileOrganizationNoOp.IsSameFileDestination(item, plan.Action))
            {
                if (row.IsSelected || row.IsMatched || !row.IsPendingPreview ||
                    !row.IsAlreadyOrganized || !HasReviewedDestination(row, item))
                    return false;
                continue;
            }

            if (item.UnitId != Guid.Empty &&
                !units.TryAdd(item.UnitId, row.IsSelected) && units[item.UnitId] != row.IsSelected)
                return false;

            if (row.IsSelected &&
                (!row.IsReadyPreview || row.ReviewState != MatchReviewState.Ready ||
                 !item.Success || item.Identity is null || !HasReviewedDestination(row, item)))
                return false;
        }

        return true;
    }

    private static bool HasReviewedDestination(FileItemViewModel row, FileOrganizationResult item) =>
        !string.IsNullOrWhiteSpace(item.NewPath) &&
        row.NewFileName == Path.GetFileName(item.NewPath) &&
        row.NewFolder == Path.GetDirectoryName(item.NewPath);

    private bool RevokePreview(bool discardRows = true)
    {
        var previous = _operation is { IsPreview: true } ? _operation : null;
        var hadReview = _review is not null;
        if (previous is null && !hadReview) return false;
        _review = null;
        if (previous is not null)
        {
            _operation = null;
            LastCancelledMatchPath = null;
            if (previous.Kind == Work.Conflict)
                BatchProgress.IsRunning = false;
        }
        if (_operation is null or { Kind: Work.Handoff })
            _discardPendingRows |= discardRows;
        previous?.Cancel();
        if (_operation is null or { Kind: Work.Handoff })
            _notificationService?.Clear();
        if (hadReview)
            NotifyReviewStateChanged();
        return true;
    }

    /// <summary>Left pane: original files loaded by the user.</summary>
    public ObservableCollection<FileItemViewModel> OriginalFiles { get; } = [];

    /// <summary>Right pane: matched/renamed file previews.</summary>
    public ObservableCollection<FileItemViewModel> MatchedFiles { get; } = [];

    /// <summary>One stable, virtualized row collection containing both Source and Matched data.</summary>
    public ObservableCollection<PairedReviewItemViewModel> PairedReviewRows { get; } = [];

    /// <summary>
    /// The paired rows shown by the active review filter. Filtering only changes what is shown:
    /// selection, Select all and Apply always use the whole reviewed plan.
    /// </summary>
    public ObservableCollection<PairedReviewItemViewModel> VisiblePairedReviewRows { get; } = [];

    private ReviewRowFilter _activeReviewFilter;

    /// <summary>Gets the review filter that decides which paired rows are visible.</summary>
    public ReviewRowFilter ActiveReviewFilter => _activeReviewFilter;

    public bool IsAllReviewFilter => _activeReviewFilter == ReviewRowFilter.All;
    public bool IsReadyReviewFilter => _activeReviewFilter == ReviewRowFilter.Ready;
    public bool IsNeedsReviewFilter => _activeReviewFilter == ReviewRowFilter.NeedsReview;

    public string AllReviewFilterLabel => UiText.Format("HomeFilterAll", PairedReviewRows.Count);
    public string ReadyReviewFilterLabel => UiText.Format("HomeFilterReady", ApplyScope.Ready);
    public string NeedsReviewFilterLabel => UiText.Format("HomeFilterNeedsReview", ApplyScope.NeedsReview);

    /// <summary>Gets whether a filter hides every loaded row, so the list explains why it is empty.</summary>
    public bool ShowEmptyReviewFilter =>
        HasFiles && !IsAllReviewFilter && VisiblePairedReviewRows.Count == 0;

    public string ReviewFilterEmptyMessage => IsNeedsReviewFilter
        ? UiText.Get("HomeFilterEmptyNeedsReview")
        : UiText.Get("HomeFilterEmptyReady");

    /// <summary>Shows all, ready or needs-review rows without touching selection or Apply scope.</summary>
    public void SetReviewRowFilter(ReviewRowFilter filter)
    {
        _activeReviewFilter = HasReviewRows ? filter : ReviewRowFilter.All;
        SyncVisiblePairedReviewRows();
        // Always notify: a chip that toggled itself off must be pushed back to the active state.
        NotifyReviewFilterChanged();
    }

    private bool IsVisibleInReviewFilter(PairedReviewItemViewModel pair) => _activeReviewFilter switch
    {
        ReviewRowFilter.Ready => pair.IsReviewMatched,
        ReviewRowFilter.NeedsReview => pair.NeedsReview,
        _ => true
    };

    private void SyncVisiblePairedReviewRows()
    {
        // Without review rows the chips are hidden and a filter would hide every source row.
        var filterReset = _activeReviewFilter != ReviewRowFilter.All && !HasReviewRows;
        if (filterReset)
            _activeReviewFilter = ReviewRowFilter.All;

        var desired = PairedReviewRows.Where(IsVisibleInReviewFilter).ToList();
        var keep = desired.ToHashSet();
        var changed = false;
        for (var index = VisiblePairedReviewRows.Count - 1; index >= 0; index--)
        {
            if (keep.Contains(VisiblePairedReviewRows[index]))
                continue;
            VisiblePairedReviewRows.RemoveAt(index);
            changed = true;
        }

        for (var index = 0; index < desired.Count; index++)
        {
            var pair = desired[index];
            if (index < VisiblePairedReviewRows.Count && ReferenceEquals(VisiblePairedReviewRows[index], pair))
                continue;
            var currentIndex = VisiblePairedReviewRows.IndexOf(pair);
            if (currentIndex < 0)
                VisiblePairedReviewRows.Insert(index, pair);
            else
                VisiblePairedReviewRows.Move(currentIndex, index);
            changed = true;
        }

        if (filterReset)
            NotifyReviewFilterChanged();
        else if (changed)
            OnPropertyChanged(nameof(ShowEmptyReviewFilter));
    }

    private void NotifyReviewFilterChanged()
    {
        OnPropertyChanged(nameof(ActiveReviewFilter));
        OnPropertyChanged(nameof(IsAllReviewFilter));
        OnPropertyChanged(nameof(IsReadyReviewFilter));
        OnPropertyChanged(nameof(IsNeedsReviewFilter));
        OnPropertyChanged(nameof(ShowEmptyReviewFilter));
        OnPropertyChanged(nameof(ReviewFilterEmptyMessage));
        // Reordering is relative to hidden rows while a filter is active.
        MoveReviewRowUpCommand.NotifyCanExecuteChanged();
        MoveReviewRowDownCommand.NotifyCanExecuteChanged();
    }

    private void NotifyApplyScopeChanged()
    {
        OnPropertyChanged(nameof(ApplyScope));
        OnPropertyChanged(nameof(ApplyScopeSummary));
        OnPropertyChanged(nameof(FileCountDisplay));
        OnPropertyChanged(nameof(ShellCompactStatusMetrics));
        OnPropertyChanged(nameof(AllReviewFilterLabel));
        OnPropertyChanged(nameof(ReadyReviewFilterLabel));
        OnPropertyChanged(nameof(NeedsReviewFilterLabel));
        OnPropertyChanged(nameof(ShowEmptyReviewFilter));
        OnPropertyChanged(nameof(CheckedFileCount));
        OnPropertyChanged(nameof(RemoveCheckedFilesLabel));
        OnPropertyChanged(nameof(CanRemoveCheckedFiles));
    }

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

    /// <summary>
    /// Asks before a file name is sent to an AI service on another computer. Production uses the
    /// native dialog when this hook is not supplied.
    /// </summary>
    internal Func<string, LlmDestination, Task<SuggestionConsent>>? SuggestionConsentPrompt { get; set; }

    /// <summary>
    /// Asks before more than a few files that are not applied yet leave the list. It receives that
    /// count and whether the whole list is cleared. Production uses the native dialog when this hook
    /// is not supplied.
    /// </summary>
    internal Func<int, bool, Task<RemoveFromListAnswer>>? RemoveFromListPrompt { get; set; }

    /// <summary>Optional review hook for testing same-series batch propagation.</summary>
    public Func<
        string,
        IReadOnlyList<MatchIdentity>,
        MediaType,
        Task<(MatchSelection? Selection, bool ApplySeriesChoice)>>?
        MatchReviewSelector { get; set; }

    /// <summary>Optional File Explorer reveal hook used by tests and alternate heads.</summary>
    public Func<string, Task<bool>>? FileRevealer { get; set; }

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

    /// <summary>Gets whether an open Review match dialog owns the next step.</summary>
    public bool IsAwaitingMatchSelection => _matchPrompt is not null;

    private object? _matchPrompt;

    private void SetMatchPrompt(object? prompt)
    {
        if (ReferenceEquals(_matchPrompt, prompt))
            return;
        _matchPrompt = prompt;
        OnPropertyChanged(nameof(IsAwaitingMatchSelection));
        OnPropertyChanged(nameof(WorkflowStepTitle));
        OnPropertyChanged(nameof(CompactWorkflowTitle));
        OnPropertyChanged(nameof(WorkflowGuidance));
        OnPropertyChanged(nameof(ApplyButtonToolTip));
    }

    /// <summary>Gets or sets a value indicating whether the folder scan is in progress.</summary>
    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    /// <summary>Gets or sets the status bar message displayed to the user.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = UiText.Get("HomeNoFiles");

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
            ? AppliedOperation.Summarize(MatchedFiles.Where(file => file.IsCompleted).Select(file => file.ReviewStatusLabel))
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
    public partial string ActiveDatasourceLabel { get; set; } = UiText.Get("HomeAuto");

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
        "episode" => UiText.Format("HomeEpisodeMode", ActiveDatasourceLabel),
        "movie"   => UiText.Format("HomeMovieMode", ActiveDatasourceLabel),
        "music"   => UiText.Format("HomeMusicMode", ActiveDatasourceLabel),
        "smart"   => UiText.Format("HomeSmartMode", ActiveDatasourceLabel),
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
        using var transition = new Transition(this);
        _inputVersion++;
        if (RevokePreview() && _operation is null)
            StatusMessage = UiText.Get("HomeDatasourceChanged");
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
    public PresetDefinitionSettings? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (!ReferenceEquals(_selectedPreset, value))
                TrySelectPreset(value);
        }
    }

    /// <summary>Gets whether a preset is currently active.</summary>
    public bool HasActivePreset => SelectedPreset is not null;

    /// <summary>Gets the display text for the Presets button (shows active preset name).</summary>
    public string PresetsButtonText => SelectedPreset is not null
        ? UiText.Format("HomeActivePreset", SelectedPreset.Name)
        : UiText.Get("HomePresets");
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

    public bool HasSelectableOriginalFiles => HasFiles && CanEditInput;

    /// <summary>Gets the number of matched rows currently approved by the user.</summary>
    public int SelectedReviewedFileCount => ApplyScope.Checked;

    /// <summary>Gets whether any Matched Names row can be checked for Apply.</summary>
    public bool HasSelectableReviewedFiles =>
        !ShellIsBusy &&
        HasCurrentReview &&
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
        : HasSelectableOriginalFiles;

    private static bool? SelectionState(int selected, int total) =>
        selected == 0 ? false : selected == total ? true : null;

    /// <summary>Gets the one count snapshot shared by the banner, Apply (N), status bar and filters.</summary>
    public HomeApplyScope ApplyScope => HomeApplyScope.From(MatchedFiles);

    /// <summary>Gets the reviewed plan summary, for example "Ready to Copy 1 file · 4 conflicts need review".</summary>
    public string ApplyScopeSummary => ApplyScope.Describe(GetSelectedRenameAction());

    private string SourceFileCountText => OriginalFiles.Count == 1
        ? UiText.Get("HomeFileCountOne")
        : UiText.Format("HomeFileCountMany", OriginalFiles.Count);

    /// <summary>Gets the source count and, once a plan is reviewed, the shared Apply summary.</summary>
    public string FileCountDisplay => HasReviewRows
        ? $"{SourceFileCountText}{HomeApplyScope.Separator}{ApplyScopeSummary}"
        : SourceFileCountText;

    public string ShellStatusMessage => StatusMessage;

    public string ShellStatusMetrics => FileCountDisplay;

    public string ShellCompactStatusMetrics => HasReviewRows ? ApplyScopeSummary : SourceFileCountText;

    public bool ShellHasLoadedItems => OriginalFiles.Count > 0;

    public bool ShellStatusIsError => WorkflowSeverity == HomeWorkflowSeverity.Error;

    public bool ShellIsBusy => IsProcessing || IsScanning;

    public bool ShellIsLoading => IsScanning;

    /// <summary>Gets the datasource selector label, including its active value.</summary>
    public string DatasourceButtonLabel => UiText.Format("HomeDatasourceButton", ActiveDatasourceLabel);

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

    public string AutomaticDatasourceText => PresetEditorViewModel.DatasourceText(AutomaticDatasource);
    public string TvMazeDatasourceText => PresetEditorViewModel.DatasourceText(TvMazeDatasource);
    public string TvDbDatasourceText => PresetEditorViewModel.DatasourceText(TvDbDatasource);
    public string TmdbTvDatasourceText => PresetEditorViewModel.DatasourceText(TmdbTvDatasource);
    public string OmdbTvDatasourceText => PresetEditorViewModel.DatasourceText(OmdbTvDatasource);
    public string ImdbLocalDatasourceText => PresetEditorViewModel.DatasourceText(ImdbLocalDatasource);
    public string WikidataDatasourceText => PresetEditorViewModel.DatasourceText(WikidataDatasource);
    public string TmdbMovieDatasourceText => PresetEditorViewModel.DatasourceText(TmdbMovieDatasource);
    public string OmdbMovieDatasourceText => PresetEditorViewModel.DatasourceText(OmdbMovieDatasource);
    public string AniListDatasourceText => PresetEditorViewModel.DatasourceText(AniListDatasource);
    public string JikanDatasourceText => PresetEditorViewModel.DatasourceText(JikanDatasource);

    /// <summary>Gets the tooltip and help text shared by every datasource menu item.</summary>
    public string DatasourceChoiceHint => UiText.Get("HomeDatasourceChoiceHint");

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
    public string SelectedConflictPolicyLabel => SelectedConflictPolicyIndex switch
    {
        <= 0 => UiText.Get("HomeAsk"),
        1 => UiText.Get("HomeSkip"),
        2 => UiText.Get("HomeAutoNumber"),
        _ => UiText.Get("HomeReplace")
    };
    public string ConflictPolicyButtonLabel => UiText.Format("HomeConflicts", SelectedConflictPolicyLabel);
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
        HasCurrentReview &&
        SelectedConflictPolicyIndex != 0 &&
        DestinationConflictCount > 0 &&
        !IsProcessing;
    public string ApplyConflictPolicyLabel =>
        SelectedConflictPolicyIndex == 0
            ? UiText.Get("HomeApplyPolicy")
            : DestinationConflictCount == 1
                ? UiText.Format("HomeApplyPolicyOne", SelectedConflictPolicyLabel)
                : UiText.Format("HomeApplyPolicyMany", SelectedConflictPolicyLabel, DestinationConflictCount);

    /// <summary>Gets whether the reviewed plan currently contains unresolved disk conflicts.</summary>
    public bool HasDestinationConflicts =>
        MatchedFiles.Any(row =>
            row.CanResolveConflict &&
            row.DestinationFileExists);

    /// <summary>Gets the display label for the selected file action.</summary>
    public string SelectedRenameActionLabel => GetSelectedRenameAction() switch
    {
        RenameAction.Copy => UiText.Get("HomeCopy"),
        RenameAction.Hardlink => UiText.Get("HomeHardlink"),
        RenameAction.Symlink => UiText.Get("HomeSymlink"),
        RenameAction.Reflink => UiText.Get("HomeRefsClone"),
        RenameAction.Clone => UiText.Get("HomeAutoClone"),
        RenameAction.Test => UiText.Get("HomeTest"),
        _ => UiText.Get("HomeMove")
    };

    /// <summary>Gets the screen-reader label for the selected file action.</summary>
    public string SelectedRenameActionAutomationName =>
        UiText.Format("HomeFileActionName", SelectedRenameActionLabel);

    /// <summary>Gets the visible file-action drop-down text, which always names the current choice.</summary>
    public string FileActionButtonText => UiText.Format("HomeFileActionButton", SelectedRenameActionLabel);

    /// <summary>Gets the file-action drop-down tooltip: the current choice, what it does and how to change it.</summary>
    public string SelectedRenameActionToolTip =>
        UiText.Format("HomeFileActionToolTip", SelectedRenameActionLabel, SelectedRenameActionDescription);

    /// <summary>Gets the Segoe Fluent glyph that pictures the selected file action.</summary>
    public string SelectedRenameActionGlyph => GetSelectedRenameAction() switch
    {
        RenameAction.Copy => "\uE8C8",
        RenameAction.Hardlink => "\uE71B",
        RenameAction.Symlink => "\uE8A7",
        _ => "\uE8DE"
    };

    public string MoveActionHint => UiText.Get("HomeMoveHint");
    public string CopyActionHint => UiText.Get("HomeCopyHint");
    public string HardlinkActionHint => UiText.Get("HomeHardlinkHint");
    public string SymlinkActionHint => UiText.Get("HomeSymlinkHint");

    /// <summary>Gets capability and preservation guidance for the selected file action.</summary>
    public string SelectedRenameActionDescription => GetSelectedRenameAction() switch
    {
        RenameAction.Move => UiText.Get("HomeMoveHint"),
        RenameAction.Copy => UiText.Get("HomeCopyHint"),
        RenameAction.Hardlink => UiText.Get("HomeHardlinkHint"),
        RenameAction.Symlink => UiText.Get("HomeSymlinkHint"),
        _ => UiText.Get("HomeSupportedActionHint")
    };

    /// <summary>Gets whether the reviewed plan can be applied with an available action.</summary>
    public bool CanApplyRenames =>
        HasFiles &&
        HomeWorkflowState.CanApply(
            !ShellIsBusy && _pendingReviewExclusions is null && _review is { } review &&
                HasCurrentReview && HasExactReviewSelection(review.Plan),
            IsProcessing,
            _review?.Plan.Action == GetSelectedRenameAction(),
            SelectedReviewedFileCount,
            IsSelectedRenameActionAvailable);

    /// <summary>Gets the single next-step action that should receive accent emphasis.</summary>
    public RenamePrimaryAction PrimaryAction =>
        HomeWorkflowState.GetPrimaryAction(OriginalFiles.Count, CanApplyRenames);

    /// <summary>Gets the Apply action label, including the exact reviewed selection count.</summary>
    public string ApplyButtonLabel => UiText.Format("HomeApplyButton", SelectedReviewedFileCount);

    /// <summary>Gets the Apply tooltip, which names the file action Apply will use and the next step.</summary>
    public string ApplyButtonToolTip =>
        UiText.Format("HomeApplyButtonToolTip", SelectedRenameActionLabel, WorkflowGuidance);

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
        _review is not null,
        IsSelectedRenameActionAvailable,
        _hasCompletedApplication,
        NeedsReviewCount,
        _failedAction.HasValue,
        _failedAction == RenameAction.Test,
        CanMatchFiles,
        _hasExplicitSourceSelection && OriginalFiles.Any(file => !file.IsSelected),
        MatchedFiles.Count(file => file.IsAlreadyOrganized),
        MatchChoiceCount,
        isAwaitingMatchSelection: IsAwaitingMatchSelection).Title;

    /// <summary>Gets inline guidance for the next workflow action.</summary>
    public string WorkflowGuidance => HomeWorkflowState.GetGuidance(
        OriginalFiles.Count,
        MatchedCount,
        SelectedReviewedFileCount,
        IsProcessing,
        _review is not null,
        IsSelectedRenameActionAvailable,
        _hasCompletedApplication,
        NeedsReviewCount,
        _failedAction.HasValue,
        canMatchFiles: CanMatchFiles,
        hasExplicitSourceSelection:
            _hasExplicitSourceSelection && OriginalFiles.Any(file => !file.IsSelected),
        alreadyOrganizedCount: MatchedFiles.Count(file => file.IsAlreadyOrganized),
        matchChoiceCount: MatchChoiceCount,
        applyScopeSummary: HasReviewRows ? ApplyScopeSummary : null,
        isAwaitingMatchSelection: IsAwaitingMatchSelection).Message;

    /// <summary>Gets severity derived from the same state used by guidance and Apply.</summary>
    public HomeWorkflowSeverity WorkflowSeverity => HomeWorkflowState.GetSeverity(
        OriginalFiles.Count,
        MatchedCount,
        SelectedReviewedFileCount,
        IsProcessing,
        _review is not null,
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
    /// <param name="postProcessPipeline">Saves the files chosen in Settings beside renamed videos.</param>
    /// <param name="matchSuggestionService">Suggests matches with the AI service set up by the user.</param>
    public HomeViewModel(
        IBatchOperationService? batchService,
        IUndoService? undoService,
        IMatchingPipeline? matchingPipeline,
        ILogger<HomeViewModel>? logger,
        ISettingsRepository? settingsRepository = null,
        IRenamePreviewService? previewService = null,
        MediaFileDiscovery? mediaFileDiscovery = null,
        IRenameRequestPlanner? workflowSettings = null,
        Func<HistorySessionViewModel, Task<bool>>? confirmUndoSession = null,
        IMediaProviderRegistry? providerRegistry = null,
        INavigationService? navigationService = null,
        IChecksumService? checksumService = null,
        IMediaInfoService? mediaInfoService = null,
        Func<int, Task<bool>>? confirmReplace = null,
        IRenameAuditLog? auditLog = null,
        IMediaServerRefresher? mediaServerRefresher = null,
        IProviderFailureDiagnostics? failureDiagnostics = null,
        PostProcessPipeline? postProcessPipeline = null,
        IMatchSuggestionService? matchSuggestionService = null
#if !MEDIAMATH_TESTS
        , IDialogService? dialogService = null
#endif
    )
    {
        _batchService = batchService;
        _undoService = undoService;
        _auditLog = auditLog;
        _mediaServerRefresher = mediaServerRefresher;
        _failureDiagnostics = failureDiagnostics;
        _postProcessPipeline = postProcessPipeline;
        _matchingPipeline = matchingPipeline;
        _settingsRepository = settingsRepository;
        _matchSuggestionService = matchSuggestionService;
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
            using var transition = new Transition(this);
            if (args.Action == NotifyCollectionChangedAction.Move)
            {
                SyncPairedReviewRows();
                return;
            }

            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var pair in PairedReviewRows)
                    if (pair.Source is { } source)
                        source.PropertyChanged -= OnOriginalRowPropertyChanged;
            }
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
            }

            // Subscribe before the first notification, and reset intent only at
            // empty, never after an add that may already have been checked.
            if (OriginalFiles.Count == 0)
            {
                _hasExplicitSourceSelection = false;
                _sourceSelectionEdited = false;
            }
            var provisional = false;
            if (_handoff is { Publishing: { } publishing } pending &&
                args.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove &&
                (args.NewItems ?? args.OldItems)?.Contains(publishing) == true)
            {
                pending.Publishing = null;
                provisional = true;
            }
            else
            {
                if (_operation?.Kind != Work.Drop || args.Action != NotifyCollectionChangedAction.Add)
                    _inputVersion++;
                if (RevokePreview() && _operation is null)
                    UpdateStatusMessage();
            }
            OnPropertyChanged(nameof(FileCount));
            OnPropertyChanged(nameof(HasFiles));
            OnPropertyChanged(nameof(CanRemoveFiles));
            ClearFilesCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(HasNoFiles));
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(FileCountDisplay));
            if (args.NewItems is not null)
                SyncSourceMatchStatuses(args.NewItems.OfType<FileItemViewModel>());
            SyncPairedReviewRows();
            NotifyReviewStateChanged();
            OnPropertyChanged(nameof(AreAllOriginalFilesSelected));

            // Refresh briefly empties the collection, but keeps the active preset.
            if (!provisional && OriginalFiles.Count == 0 && !(_operation?.Kind == Work.Scan && HasActivePreset))
            {
                ActiveMatchMode = "none";
                ActiveDatasource = "auto";
                ActiveDatasourceLabel = UiText.Get("HomeAuto");
            }
        };

        MatchedFiles.CollectionChanged += (_, args) =>
        {
            var reset = args.Action == NotifyCollectionChangedAction.Reset;
            var externalEdit = _transitionDepth == 0 || (reset && _review is not null);
            using var transition = new Transition(this);
            if (externalEdit && RevokePreview(discardRows: false) && _operation is null)
                StatusMessage = UiText.Get("HomeReviewChanged");
            if (reset)
            {
                foreach (var pair in PairedReviewRows)
                    if (pair.Review is { } review)
                        review.PropertyChanged -= OnMatchedRowPropertyChanged;
            }
            if (reset && HasCompletedBatch)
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
        if (e.PropertyName is not (nameof(FileItemViewModel.IsSelected) or nameof(FileItemViewModel.FilePath)) ||
            sender is not FileItemViewModel row || !OriginalFiles.Contains(row))
            return;

        using var transition = new Transition(this);
        if (e.PropertyName == nameof(FileItemViewModel.IsSelected))
        {
            _hasExplicitSourceSelection = true;
            _sourceSelectionEdited = true;
        }
        if (e.PropertyName == nameof(FileItemViewModel.IsSelected) &&
            _handoff is { } pending && ReferenceEquals(pending.Selecting, row))
        {
            pending.Selecting = null;
        }
        else
        {
            _handoff?.OriginalChecks.Remove(row);
            _inputVersion++;
            if (RevokePreview() && (_operation is null or { Kind: Work.Handoff }))
                StatusMessage = UiText.Get("HomeSelectionChanged");
        }
        if (_updatingSourceSelection) return;
        OnPropertyChanged(nameof(AreAllOriginalFilesSelected));
        NotifyReviewStateChanged();
    }

    private void OnMatchedRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not FileItemViewModel file || !MatchedFiles.Contains(file)) return;
        using var transition = new Transition(this);
        switch (e.PropertyName)
        {
            case nameof(FileItemViewModel.PreviewWarning):
            case nameof(FileItemViewModel.RetainedCandidates):
                if (sender is FileItemViewModel { ReviewState: MatchReviewState.Ambiguous })
                    NotifyWorkflowGuidanceChanged();
                break;
            case nameof(FileItemViewModel.IsSelected):
                _reviewSelectionVersion++;
                if (_pendingReviewExclusions is { } excluded)
                {
                    if (!file.IsSelected && !excluded.Contains(file))
                        excluded.UnionWith(ReviewedUnit(file));
                    return;
                }
                SetReviewSelection(ReviewedUnit(file), file.IsSelected);
                NotifyReviewSelectionChanged();
                NotifyReviewStateChanged();
                break;
            case nameof(FileItemViewModel.IsMatched):
            case nameof(FileItemViewModel.MatchConfidence):
            case nameof(FileItemViewModel.ReviewState):
            case nameof(FileItemViewModel.ApplicationState):
                if (IsInSelectedUnit(file)) _reviewSelectionVersion++;
                if (e.PropertyName is nameof(FileItemViewModel.IsMatched)
                    or nameof(FileItemViewModel.ReviewState))
                {
                    OnPropertyChanged(nameof(MatchedCount));
                    OnPropertyChanged(nameof(NeedsReviewCount));
                    OnPropertyChanged(nameof(FileCountDisplay));
                }
                NotifyReviewSelectionChanged();
                foreach (var source in OriginalFiles)
                {
                    if (source.RowId == file.RowId)
                        source.ApplySourceMatch(file);
                }
                NotifyReviewStateChanged();
                break;
            case nameof(FileItemViewModel.FilePath):
            case nameof(FileItemViewModel.UnitId):
            case nameof(FileItemViewModel.NewFileName):
            case nameof(FileItemViewModel.NewFolder):
                if (IsInSelectedUnit(file)) _reviewSelectionVersion++;
                if (e.PropertyName == nameof(FileItemViewModel.FilePath))
                {
                    SyncSourceMatchStatuses();
                    SyncPairedReviewRows();
                }
                NotifyReviewStateChanged();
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

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyState));
        NotifyInputAvailabilityChanged();
    }

    partial void OnSelectedRenameActionIndexChanged(int value)
    {
        using var transition = new Transition(this);
        _inputVersion++;
        var wasSendingEpisodes = _operation?.Kind == Work.Episodes;
        var hadPreview = RevokePreview();
        var hadReviewedRows = MatchedFiles.Count > 0;
        if (_operation is null)
        {
            InvalidateApprovedPlan();
            if (hadReviewedRows && !_discardPendingRows)
                MatchedFiles.Clear();
        }
        OnPropertyChanged(nameof(SelectedRenameActionLabel));
        OnPropertyChanged(nameof(SelectedRenameActionDescription));
        OnPropertyChanged(nameof(SelectedRenameActionAutomationName));
        OnPropertyChanged(nameof(FileActionButtonText));
        OnPropertyChanged(nameof(SelectedRenameActionToolTip));
        OnPropertyChanged(nameof(SelectedRenameActionGlyph));
        OnPropertyChanged(nameof(IsSelectedRenameActionAvailable));
        OnPropertyChanged(nameof(IsSelectedRenameActionUnavailable));
        OnPropertyChanged(nameof(IsMoveRenameAction));
        OnPropertyChanged(nameof(IsCopyRenameAction));
        OnPropertyChanged(nameof(IsHardlinkRenameAction));
        OnPropertyChanged(nameof(IsSymlinkRenameAction));
        NotifyReviewStateChanged();
        if ((hadPreview || hadReviewedRows) && _operation is null)
        {
            _notificationService?.Clear();
            StatusMessage = wasSendingEpisodes
                ? UiText.Get("HomeResendEpisodes")
                : UiText.Get("HomeActionChanged");
        }
    }

    partial void OnIsProcessingChanged(bool value)
    {
        NotifyInputAvailabilityChanged();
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

    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private void SelectRenameAction(string action)
    {
        if (!CanEditInput) return;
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
    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private async Task AddFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        if (!CanReplaceInput) return;
        using var operation = BeginOperation(Work.Scan);
        SelectedFolder = folder.Path;
        IsScanning = true;
        StatusMessage = UiText.Format("HomeScanning", folder.Name);

        try
        {
            await ScanFolderAsync(folder.Path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to scan folder {Folder}", folder.Path);
            StatusMessage = UiText.Format("HomeScanError", FailureText.Describe(ex));
            _notificationService?.ShowError(UiText.Format("HomeScanFailed", FailureText.Describe(ex)));
        }
        finally
        {
            UpdateStatusMessage();
            IsScanning = false;
        }
    }
#endif

    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private void RemoveSelected(string? rowKey)
    {
        if (!CanReplaceInput || string.IsNullOrWhiteSpace(rowKey)) return;
        var pair = PairedReviewRows.FirstOrDefault(row => row.Key == rowKey);
        if (pair is null) return;
        using var transition = new Transition(this);
        if (pair.IsEpisodeWithoutFile)
        {
            RemoveUnpairedEpisode(pair);
            return;
        }

        RevokePreview();
        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
        if (pair.Source is { } source)
            OriginalFiles.Remove(source);
        if (pair.Review is { } review)
            MatchedFiles.Remove(review);
        if (!HasFiles)
            _discardPendingRows = true;
        if (HasCompletedBatch)
        {
            _completedItemCount = MatchedFiles.Count(file => file.IsCompleted);
            if (_completedItemCount == 0)
                ResetCompletedBatch();
        }
        UpdateStatusMessage();
    }

    private bool CanClearFiles => CanEditInput && HasFiles;

    // Ask before more than this many files that are not applied yet leave the list.
    private const int RemoveFromListConfirmationThreshold = 3;
    private bool _skipRemoveFromListConfirmation;

    // While a match still publishes rows, removing rows throws its results away, so a row counts
    // by its source check, not by the match check that stays off until the match finishes.
    private bool IsMatchPublishingRows => _operation is { Kind: Work.Preview or Work.Episodes };

    private bool IsCheckedFileRow(PairedReviewItemViewModel pair) =>
        !pair.IsEpisodeWithoutFile &&
        (IsMatchPublishingRows && pair.Source is { } source ? source.IsSelected : pair.IsIncluded);

    /// <summary>Gets how many checked rows Remove checked files takes off the list.</summary>
    public int CheckedFileCount => PairedReviewRows.Count(IsCheckedFileRow);

    /// <summary>Gets the Remove checked files menu text, which includes the checked row count.</summary>
    public string RemoveCheckedFilesLabel => UiText.Format("HomeRemoveCheckedFiles", CheckedFileCount);

    /// <summary>Gets whether files can leave the list, which enables the Remove drop-down.</summary>
    public bool CanRemoveFiles => CanClearFiles;

    /// <summary>Gets whether Remove checked files can run now.</summary>
    public bool CanRemoveCheckedFiles => CanEditInput && CheckedFileCount > 0;

    /// <summary>Removes the checked rows from the list without touching the files on disk.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveCheckedFiles))]
    private async Task RemoveCheckedFilesAsync()
    {
        if (!CanReplaceInput) return;
        var rows = PairedReviewRows.Where(IsCheckedFileRow).Select(pair => (pair.Source, pair.Review)).ToArray();
        if (rows.Length == 0 ||
            !await ConfirmRemoveFromListAsync(rows.Count(row => row.Review?.IsCompleted != true), clearList: false))
            return;
        // The dialog does not pause background work, so a match can publish or finish rows meanwhile
        // and change which check a row shows. Remove the confirmed rows that are still listed.
        var sources = rows.Select(row => row.Source).OfType<FileItemViewModel>()
            .ToHashSet(ReferenceEqualityComparer.Instance);
        var reviews = rows.Where(row => row.Source is null).Select(row => row.Review).OfType<FileItemViewModel>()
            .ToHashSet(ReferenceEqualityComparer.Instance);
        var confirmed = PairedReviewRows
            .Where(pair => pair.Source is { } source
                ? sources.Contains(source)
                : pair.Review is { } review && reviews.Contains(review))
            .Select(pair => (pair.Source, pair.Review))
            .ToArray();
        if (!CanReplaceInput || confirmed.Length == 0)
        {
            StatusMessage = UiText.Get("HomeRemoveFromListChanged");
            return;
        }

        using var transition = new Transition(this);
        RevokePreview();
        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
        foreach (var (source, review) in confirmed)
        {
            if (source is not null)
                OriginalFiles.Remove(source);
            if (review is not null)
                MatchedFiles.Remove(review);
        }
        if (!HasFiles)
            _discardPendingRows = true;
        if (HasCompletedBatch)
        {
            _completedItemCount = MatchedFiles.Count(file => file.IsCompleted);
            if (_completedItemCount == 0)
                ResetCompletedBatch();
        }
        StatusMessage = confirmed.Length == 1
            ? UiText.Get("HomeRemovedFromListOne")
            : UiText.Format("HomeRemovedFromList", confirmed.Length);
    }

    /// <summary>
    /// Starts over: removes every row, its match and preview, the filter and notifications,
    /// without touching the files on disk. Running preview work is cancelled and its rows ignored.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClearFiles))]
    private async Task ClearFilesAsync()
    {
        if (!CanReplaceInput || !HasFiles) return;
        var pending = PairedReviewRows.Count(pair => !pair.IsEpisodeWithoutFile && pair.Review?.IsCompleted != true);
        if (!await ConfirmRemoveFromListAsync(pending, clearList: true) || !CanReplaceInput || !HasFiles)
            return;

        using var transition = new Transition(this);
        RevokePreview();
        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
        OriginalFiles.Clear();
        MatchedFiles.Clear();
        _discardPendingRows = true;
        if (HasCompletedBatch)
            ResetCompletedBatch();
        _notificationService?.Clear();
        StatusMessage = UiText.Get("HomeListCleared");
    }

    private async Task<bool> ConfirmRemoveFromListAsync(int pending, bool clearList)
    {
        if (pending <= RemoveFromListConfirmationThreshold || _skipRemoveFromListConfirmation)
            return true;
        var answer = await (RemoveFromListPrompt ?? AskToRemoveFromListAsync)(pending, clearList);
        if (answer.Remove && answer.DontAskAgain)
            _skipRemoveFromListConfirmation = true;
        return answer.Remove;
    }

#if !MEDIAMATH_TESTS
    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private async Task AddFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        if (CanReplaceInput)
            AddFiles(files.Select(f => f.Path));
    }
#endif

    [RelayCommand(CanExecute = nameof(HasSelectableOriginalFiles))]
    private void SelectAll() => SetOriginalFilesSelected(true);

    /// <summary>Sets every Source Files row to one selection state.</summary>
    public void SetOriginalFilesSelected(bool isSelected)
    {
        if (!HasFiles || _updatingSourceSelection) return;
        if (!CanEditInput && (isSelected || _handoff?.CanClearSelection != true)) return;
        using var transition = new Transition(this);
        if (_handoff is { } pending)
            pending.CanClearSelection = false;
        else if (!_hasExplicitSourceSelection || OriginalFiles.Any(file => file.IsSelected != isSelected))
        {
            _inputVersion++;
            if (RevokePreview())
                StatusMessage = UiText.Get("HomeSelectionChanged");
        }
        _hasExplicitSourceSelection = true;
        _sourceSelectionEdited = true;
        _updatingSourceSelection = true;
        try
        {
            if (_handoff is not null)
                ApplyHandoffSelection(file => file.IsSelected = isSelected);
            else
                foreach (var file in OriginalFiles)
                    file.IsSelected = isSelected;
        }
        finally
        {
            _updatingSourceSelection = false;
        }
        OnPropertyChanged(nameof(AreAllOriginalFilesSelected));
        NotifyReviewStateChanged();
    }

    [RelayCommand(CanExecute = nameof(HasSelectableReviewedFiles))]
    private void SelectAllReviewed() => SetReviewedFilesSelected(true);

    /// <summary>Sets every selectable Matched Names row to one checked-for-Apply state.</summary>
    public void SetReviewedFilesSelected(bool isSelected)
    {
        if (!CanEditInput || (isSelected && !HasSelectableReviewedFiles)) return;
        if (_pendingReviewExclusions is { } excluded)
        {
            if (!isSelected)
                excluded.UnionWith(MatchedFiles);
            return;
        }
        using var transition = new Transition(this);
        var targets = MatchedFiles.Where(file => !isSelected || file.IsReadyPreview).ToArray();
        SetReviewSelection(targets, isSelected);
        NotifyReviewSelectionChanged();
        NotifyReviewStateChanged();
    }

    public void SetIncludedFilesSelected(bool isSelected)
    {
        if (HasReviewRows)
            SetReviewedFilesSelected(isSelected);
        else
            SetOriginalFilesSelected(isSelected);
    }

    private FileItemViewModel[] ReviewedUnit(FileItemViewModel row) =>
        row.UnitId == Guid.Empty
            ? [row]
            : MatchedFiles.Where(file => file.UnitId == row.UnitId).ToArray();

    private bool IsInSelectedUnit(FileItemViewModel row) =>
        row.IsSelected || row.UnitId != Guid.Empty &&
            MatchedFiles.Any(file => file.UnitId == row.UnitId && file.IsSelected);

    private void SetReviewSelection(FileItemViewModel[] files, bool selected)
    {
        // An observer can uncheck a member either before or after its turn in
        // this loop. Skip it going forward and clear any already checked peers.
        var excluded = _pendingReviewExclusions = [];
        try
        {
            if (selected)
            {
                foreach (var file in files)
                    if (file.IsReadyPreview && !excluded.Contains(file))
                        file.IsSelected = true;
            }
            else
            {
                excluded.UnionWith(files);
            }

            // Clearing a peer can itself uncheck a different unit.
            while (excluded.Count != 0)
            {
                foreach (var file in excluded.ToArray())
                {
                    file.IsSelected = false;
                    excluded.Remove(file);
                }
            }
        }
        finally
        {
            _pendingReviewExclusions = null;
        }
    }

    // An abandoned provider may still be running. The installed owner, not that
    // provider's outstanding Task, decides whether a deliberate retry can start.
    [RelayCommand(CanExecute = nameof(CanMatchFiles), AllowConcurrentExecutions = true)]
    private Task MatchAsync() => CanStart ? PreviewAsync(null) : Task.CompletedTask;

    internal string? LastCancelledMatchPath { get; private set; }

    /// <summary>Builds a nonmutating Rename review from one explicitly selected Episodes series.</summary>
    public Task<FileItemViewModel?> PreviewEpisodesHandoffAsync(EpisodesRenameHandoffEventArgs handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        return CanSendEpisodes ? PreviewAsync(handoff) : Task.FromResult<FileItemViewModel?>(null);
    }

    private async Task<FileItemViewModel?> PreviewAsync(EpisodesRenameHandoffEventArgs? handoff)
    {
        var input = new PreviewInput(this);
        var filePaths = input.Paths.ToArray();
        if (handoff is null && filePaths.Length == 0)
        {
            StatusMessage = UiText.Get("HomeSelectSourceToMatch");
            return null;
        }

        if (handoff is not null && _previewService is not IOptionsRenamePreviewService)
        {
            StatusMessage = UiText.Get("HomeEpisodePreviewUnavailable");
            return null;
        }

        if (_previewService is null)
        {
            StatusMessage = UiText.Get("HomePreviewUnavailable");
            return null;
        }

        if (!IsSelectedRenameActionAvailable)
        {
            StatusMessage = HomeWorkflowState.UnavailableActionMessage;
            return null;
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var incompatibleCount = 0;
        if (handoff is not null)
        {
            var handedOff = handoff.LoadedFiles.ToHashSet(comparer);
            var loaded = filePaths.Where(path => handedOff.Contains(path) && File.Exists(path)).ToArray();
            filePaths = loaded.Where(path => IsEpisodeHandoffCompatible(path, handoff)).ToArray();
            incompatibleCount = loaded.Length - filePaths.Length;
        }

        using var operation = BeginOperation(handoff is null ? Work.Preview : Work.Episodes);
        using var failureScope = _failureDiagnostics?.BeginScope();
        var ct = operation.Token;
        try
        {
            using (new Transition(this))
            {
                ct.ThrowIfCancellationRequested();
                LastCancelledMatchPath = null;
                InvalidateApprovedPlan();
                _notificationService?.Clear();
                MatchedFiles.Clear();
                ct.ThrowIfCancellationRequested();
                if (filePaths.Length == 0)
                {
                    StatusMessage =
                        UiText.Get("HomeNoCompatibleEpisodes");
                    _notificationService?.ShowError(StatusMessage);
                    return null;
                }

                StatusMessage = handoff is null
                    ? UiText.Get("HomeMatching")
                    : UiText.Format("HomePreparingEpisodePreview", handoff.Series.Name);
            }

            ct.ThrowIfCancellationRequested();
            var configuration = await GetPreviewConfigurationAsync(filePaths, input.Preset, ct);
            ct.ThrowIfCancellationRequested();
            var options = CreatePreviewOptions(input.Datasource, handoff);
            var planItems = new List<FileOrganizationResult>();
            var groups = filePaths
                .GroupBy(path => (Pattern: configuration.Patterns[path], OutputRoot: configuration.RootFor(path)))
                .ToArray();
            var operationPreview = _previewService as IOptionsRenamePreviewService;
            // A handoff already has its episodes, so it needs no lookups that could make rows wait.
            var livePlans = operationPreview is not null && handoff is null
                ? await PreviewWithLiveRowsAsync(
                    groups.SelectMany(group => group).ToArray(),
                    batch => PreviewBatch.PreviewGroupsAsync(
                        groups,
                        (group, token) => operationPreview.PreviewPlanAsync(
                            group.ToList(),
                            group.Key.Pattern,
                            group.Key.OutputRoot,
                            input.Action,
                            options with { PreviewBatch = batch },
                            token),
                        ct),
                    configuration,
                    operation,
                    input)
                : null;
            for (var index = 0; index < groups.Length; index++)
            {
                var group = groups[index];
                FileOrganizationPlan groupPlan;
                if (livePlans is not null)
                {
                    groupPlan = livePlans[index];
                }
                else if (operationPreview is not null)
                {
                    groupPlan = await operationPreview.PreviewPlanAsync(
                        group.ToList(),
                        group.Key.Pattern,
                        group.Key.OutputRoot,
                        input.Action,
                        options,
                        ct);
                }
                else if (options.Datasource is null)
                {
                    groupPlan = await _previewService.PreviewPlanAsync(
                        group.ToList(),
                        group.Key.Pattern,
                        group.Key.OutputRoot,
                        input.Action,
                        ct);
                }
                else if (_previewService is IDatasourceRenamePreviewService datasourcePreview)
                {
                    groupPlan = await datasourcePreview.PreviewPlanAsync(
                        group.ToList(),
                        group.Key.Pattern,
                        group.Key.OutputRoot,
                        input.Action,
                        options.Datasource,
                        ct);
                }
                else
                {
                    throw new NotSupportedException(
                        UiText.Format("HomeUnsupportedDatasource", input.Datasource)).Localized();
                }

                ct.ThrowIfCancellationRequested();
                planItems.AddRange(groupPlan.Items.Select(configuration.ResolveDestination));
            }

            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                configuration.OutputRoot,
                input.Action,
                planItems,
                configuration.RemoveEmptyFolders ? _sourceFolders.ToArray() : null);
            if (handoff is null)
                plan = await ReviewAmbiguousMatchesAsync(plan, configuration, ct);
            ct.ThrowIfCancellationRequested();
            plan = CompanionPlanBuilder.Expand(
                plan,
                configuration.IncludeCompanions,
                configuration.IncludeCompanions);
            plan = ValidatePlanSafety(plan).Plan;

            // Await resumes on the caller's UI context. Posting individual rows would
            // let them outlive this owner, or make Apply available before they exist.
            using var transition = new Transition(this);
            if (!operation.IsCurrent || !input.Matches(this)) return null;
            var requested = filePaths.ToHashSet(comparer);
            if (plan.Items.Any(item => !requested.Contains(item.OriginalPath) &&
                (CompanionFileMatcher.FindOwningPrimary(item.OriginalPath, filePaths) is not { } primary ||
                 !requested.Contains(primary))))
            {
                throw new InvalidOperationException(UiText.Get("HomeUnrequestedSource")).Localized();
            }

            RefreshPreviewRows(plan, resetPaths: null, ct);
            if (!operation.IsCurrent || !input.Matches(this)) return null;
            _review = new Review(input, configuration, plan, CreateAlignment(handoff, plan));
            SyncAlignment();
            var previewCount = MatchedCount;
            var alreadyOrganizedCount = plan.Items.Count(item =>
                FileOrganizationNoOp.IsSameFileDestination(item, plan.Action) ||
                FileOrganizationNoOp.HasAlreadyOrganizedMessage(item));
            var needsReview = plan.Items.Count(item =>
                item.Success is false &&
                !IsSkipped(item));
            if (handoff is not null)
            {
                var skippedText = incompatibleCount > 0
                    ? UiText.Format("HomeIncompatibleFiles", incompatibleCount)
                    : string.Empty;
                StatusMessage = previewCount == 0 && alreadyOrganizedCount == plan.Items.Count
                    ? UiText.Get("HomeNothingToApply")
                    : previewCount == 0
                        ? UiText.Format("HomeEpisodeNoMatch", handoff.Series.Name, skippedText)
                        : alreadyOrganizedCount > 0
                            ? UiText.Format("HomeEpisodeOrganized", previewCount, alreadyOrganizedCount, handoff.Series.Name, skippedText)
                            : UiText.Format("HomeEpisodePreview", previewCount, plan.Items.Count, handoff.Series.Name, skippedText);
            }
            else if (previewCount == 0 &&
                alreadyOrganizedCount == plan.Items.Count)
            {
                StatusMessage = UiText.Get("HomeNothingToApply");
            }
            else if (HomeWorkflowState.NeedsOnlyMatchChoices(previewCount, needsReview, MatchChoiceCount))
            {
                // The persistent workflow bar owns the single actionable choice warning.
                StatusMessage = WithSkippedServices(UiText.Get("HomeFilesUnchanged"), failureScope);
                _notificationService?.Clear();
                return null;
            }
            else if (previewCount == 0)
            {
                StatusMessage = UiText.Get("HomeNoValidMatches");
            }
            else if (needsReview > 0)
            {
                StatusMessage =
                    alreadyOrganizedCount > 0
                        ? UiText.Format("HomePreviewReviewOrganized", previewCount, alreadyOrganizedCount, needsReview)
                        : UiText.Format("HomePreviewReview", previewCount, needsReview);
            }
            else
            {
                StatusMessage = alreadyOrganizedCount > 0
                    ? UiText.Format("HomePreviewOrganized", previewCount, alreadyOrganizedCount)
                    : UiText.Format("HomePreviewReady", previewCount, plan.Items.Count);
            }
            StatusMessage = WithSkippedServices(StatusMessage, failureScope);
            if (!operation.IsCurrent) return null;
            if (previewCount > 0 && incompatibleCount > 0)
                _notificationService?.ShowWarning(StatusMessage);
            else if (handoff is null && previewCount == 0 && alreadyOrganizedCount != plan.Items.Count)
                _notificationService?.ShowError(StatusMessage);
            else
                PublishPlanOutcome(plan, StatusMessage, HasSkippedServices(failureScope));
            return operation.IsCurrent && HasCurrentReview
                ? MatchedFiles.FirstOrDefault(row => row.IsMatched)
                : null;
        }
        catch (Exception) when (!operation.IsCurrent)
        {
            // A superseded request owns neither feedback nor the new review.
        }
        catch (Exception ex)
        {
            using var transition = new Transition(this);
            InvalidateApprovedPlan();
            _discardPendingRows = true;
            _logger.LogError(ex, "Matching failed");
            StatusMessage = handoff is null
                ? UiText.Format("HomeMatchError", FailureText.Describe(ex))
                : UiText.Format("HomeEpisodePreviewError", FailureText.Describe(ex));
            _notificationService?.ShowError(StatusMessage);
        }
        return null;
    }

    /// <summary>
    /// Shows each file's match as soon as it is ready. The rows can't be checked or applied until the
    /// caller installs the review, after the conflict checks of the whole batch. Every update runs here,
    /// on the caller's UI context, so a row can't outlive the operation that owns it.
    /// </summary>
    private async Task<IReadOnlyList<FileOrganizationPlan>> PreviewWithLiveRowsAsync(
        IReadOnlyList<string> orderedPaths,
        Func<PreviewBatch, Task<IReadOnlyList<FileOrganizationPlan>>> startPreview,
        PreviewConfiguration configuration,
        Operation operation,
        PreviewInput input)
    {
        var arrivals = Channel.CreateUnbounded<FileOrganizationResult>();
        var preview = startPreview(new PreviewBatch(new ChannelProgress(arrivals.Writer)));
        _ = preview.ContinueWith(
            _ => arrivals.Writer.TryComplete(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var order = new Dictionary<string, int>(comparer);
        foreach (var path in orderedPaths)
            order.TryAdd(path, order.Count);

        while (!preview.IsCompleted && await arrivals.Reader.WaitToReadAsync())
        {
            ShowArrivals();
            // Pages with many quick matches stay responsive when rows arrive in groups.
            await Task.WhenAny(preview, Task.Delay(LiveRowInterval));
        }

        ShowArrivals();
        return await preview;

        void ShowArrivals()
        {
            using var transition = new Transition(this);
            while (arrivals.Reader.TryRead(out var arrived))
            {
                // A companion gets its row from its video, once the plan is complete.
                if (!operation.IsCurrent || !input.Matches(this) ||
                    !order.TryGetValue(arrived.OriginalPath, out var position) ||
                    MatchedFiles.Any(row => comparer.Equals(row.FilePath, arrived.OriginalPath)) ||
                    CompanionFileMatcher.FindOwningPrimary(arrived.OriginalPath, orderedPaths) is { } owner &&
                    !comparer.Equals(owner, arrived.OriginalPath))
                {
                    continue;
                }

                var index = MatchedFiles.Count;
                while (index > 0 && order.GetValueOrDefault(MatchedFiles[index - 1].FilePath) > position)
                    index--;
                MatchedFiles.Insert(index, FileItemViewModel.FromPreview(
                    configuration.ResolveDestination(arrived),
                    OriginalFiles.FirstOrDefault(file => comparer.Equals(file.FilePath, arrived.OriginalPath)),
                    action: input.Action));
            }
        }
    }

    private static readonly TimeSpan LiveRowInterval = TimeSpan.FromMilliseconds(100);

    private sealed class ChannelProgress(ChannelWriter<FileOrganizationResult> writer)
        : IProgress<FileOrganizationResult>
    {
        public void Report(FileOrganizationResult value) => writer.TryWrite(value);
    }

    private static MatchingOptions CreatePreviewOptions(
        string datasource,
        EpisodesRenameHandoffEventArgs? handoff,
        Episode? assignedEpisode = null)
    {
        if (handoff is null)
        {
            return new MatchingOptions(
                datasource: string.IsNullOrWhiteSpace(datasource) ||
                    string.Equals(datasource, "auto", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : datasource) { DeferCompanionExpansion = true };
        }

        var mediaType = string.Equals(handoff.ProviderName, "AniDB", StringComparison.OrdinalIgnoreCase)
            ? MediaType.Anime
            : MediaType.TvSeries;
        var selection = new MatchSelection(
            handoff.ProviderName,
            handoff.Series.StableId,
            title: handoff.Series.Name,
            year: handoff.SeriesInfo.StartDate?.Year,
            mediaType: mediaType);
        return new MatchingOptions(
            mediaType: mediaType,
            selection: selection,
            episodeSeriesContext: new EpisodeSeriesContext(
                handoff.ProviderName,
                handoff.Series,
                handoff.SeriesInfo,
                handoff.Episodes,
                assignedEpisode)) { DeferCompanionExpansion = true };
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
            ct.ThrowIfCancellationRequested();
            var preview = reviewedItems[index];
            if (!IsUnresolvedCandidatePrimary(plan with { Items = reviewedItems }, preview))
                continue;

            var selection = await SelectMatchSelectionAsync(
                    preview.OriginalPath,
                    preview.Candidates!,
                    preview.MediaType,
                    ct)
                .ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (selection is null)
            {
                LastCancelledMatchPath = preview.OriginalPath;
                continue;
            }

            var selected = await selectionPreview
                .PreviewSelectedAsync(
                    preview.OriginalPath,
                    selection.Selection,
                    configuration.Patterns[preview.OriginalPath],
                    configuration.RootFor(preview.OriginalPath),
                    ct)
                .ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            reviewedItems[index] = configuration.ResolveDestination(selected);
            if (!selection.ApplySeriesChoice || !selected.Success || selected.Identity is null)
                continue;

            // A series choice only edits the preview of compatible, still-unresolved rows.
            for (var targetIndex = 0; targetIndex < reviewedItems.Count; targetIndex++)
            {
                var target = reviewedItems[targetIndex];
                if (targetIndex == index ||
                    !CanPropagateSeriesSelection(
                        plan with { Items = reviewedItems },
                        preview,
                        target,
                        selection.Selection,
                        selected.Identity))
                {
                    continue;
                }

                var propagated = await selectionPreview
                    .PreviewSelectedAsync(
                        target.OriginalPath,
                        selection.Selection,
                        configuration.Patterns[target.OriginalPath],
                        configuration.RootFor(target.OriginalPath),
                        ct)
                    .ConfigureAwait(true);
                ct.ThrowIfCancellationRequested();
                if (propagated.Success && propagated.Identity is not null)
                    reviewedItems[targetIndex] = configuration.ResolveDestination(propagated);
            }
        }

        return plan with { Items = reviewedItems };
    }

    /// <summary>
    /// Returns whether a reviewed series choice may also be proposed for <paramref name="target"/>.
    /// Only unresolved primary rows of the same source series, with compatible filename and
    /// series-folder years and the chosen provider ID among their own candidates, qualify.
    /// </summary>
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
            IsSkipped(target) ||
            target.Warnings.Any(warning =>
                warning.Contains("conflict", StringComparison.OrdinalIgnoreCase)) ||
            PathsReferToSameLocation(source.OriginalPath, target.OriginalPath) ||
            IsSameUnit(plan, source, target))
        {
            return false;
        }

        if (!TryResolveRecoveryTarget(plan, target.OriginalPath, out var targetPrimary) ||
            !PathsReferToSameLocation(targetPrimary.OriginalPath, target.OriginalPath))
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

        var selectedYear = selectedIdentity.Year ?? selection.Year;
        if (sourceScope.Year is { } sourceYear &&
            selectedYear is { } chosenYear &&
            sourceYear != chosenYear)
        {
            return false;
        }

        var expectedYear = selectedYear ?? sourceScope.Year;
        if (targetScope.Year is { } targetYear &&
            (expectedYear is not { } expected || targetYear != expected))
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
    /// filename has none: the parent of a Season folder (Plex/Kodi layout), or a parent
    /// folder whose title matches the file's series title.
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
        FileOrganizationResult item) =>
        !item.Success &&
        item.Candidates is { Count: > 1 } &&
        !IsSkipped(item) &&
        !item.Warnings.Any(warning =>
            warning.Contains("conflict", StringComparison.OrdinalIgnoreCase)) &&
        TryResolveRecoveryTarget(plan, item.OriginalPath, out var primary) &&
        PathsReferToSameLocation(primary.OriginalPath, item.OriginalPath);

    private static MatchSuggestion ToMatchSuggestion(MatchIdentity identity) => new(
        identity.ProviderSource,
        identity.Confidence ?? 0,
        identity.Title,
        identity.Year ?? identity.PremiereYear,
        identity.DisplayText,
        identity.ProviderId,
        identity.Network,
        identity.Country,
        identity.Synopsis,
        identity.PosterUrl,
        identity.ProviderKey,
        identity.Status,
        identity.EpisodeTitle);

    private async Task<ReviewedMatchSelection?> SelectMatchSelectionAsync(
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
        var prompt = UiText.Format("HomeWaitingForSelection", sourceLabel);
        StatusMessage = prompt;
        var matchPrompt = new object();
        SetMatchPrompt(matchPrompt);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (MatchReviewSelector is not null)
            {
                var reviewed = await MatchReviewSelector(filePath, candidates, mediaType);
                return reviewed.Selection is null
                    ? null
                    : new ReviewedMatchSelection(reviewed.Selection, reviewed.ApplySeriesChoice);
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

            var suggestions = candidates
                .Select(ToMatchSuggestion)
                .ToList();
            return await ShowReviewedMatchSelectionDialogAsync(
                filePath,
                sourceLabel,
                suggestions,
                mediaType,
                providerIdOnly);
        }
        finally
        {
            // A replacement operation may already show its own prompt.
            if (ReferenceEquals(_matchPrompt, matchPrompt))
                SetMatchPrompt(null);
            if (!ct.IsCancellationRequested && ReferenceEquals(StatusMessage, prompt))
                StatusMessage = previousStatus;
        }
    }

    [RelayCommand(CanExecute = nameof(CanChooseMatch))]
    private Task ChooseMatchAsync(FileItemViewModel? row) =>
        RecoverMatchAsync(row, providerIdOnly: false);

    [RelayCommand(CanExecute = nameof(CanMatchByProviderId))]
    private Task MatchByProviderIdAsync(FileItemViewModel? row) =>
        RecoverMatchAsync(row, providerIdOnly: true);

    [RelayCommand(CanExecute = nameof(CanSuggestMatch))]
    private Task SuggestMatchAsync(FileItemViewModel? row) =>
        RecoverMatchAsync(row, providerIdOnly: false, suggest: true);

    [RelayCommand(CanExecute = nameof(CanEditReviewedMatch))]
    private Task EditMatchAsync(FileItemViewModel? row) =>
        RecoverMatchAsync(row, providerIdOnly: false);

    [RelayCommand(CanExecute = nameof(CanEditRowDestination))]
    private async Task EditReviewDestinationAsync(FileItemViewModel? row)
    {
        if (row is null || !CanEditRowDestination(row)) return;
        var review = _review;
        var fileName = DestinationFileNameEditor is not null
            ? await DestinationFileNameEditor(row)
            : await PromptForDestinationFileNameAsync(row);
        if (fileName is not null && ReferenceEquals(_review, review) && CanEditRowDestination(row))
            UpdateReviewedDestination(row, fileName, row.PreviewDestinationFolder);
    }

    [RelayCommand(CanExecute = nameof(CanRematchRow))]
    private async Task RematchRowAsync(FileItemViewModel? row)
    {
        if (!CanStart) return;
        if (row is null ||
            !TryResolveRecoveryTarget(row, out var primary) ||
            _review is not { } review ||
            _previewService is not { } previewService ||
            !review.Configuration.Patterns.TryGetValue(primary.OriginalPath, out var pattern))
        {
            StatusMessage = UiText.Get("HomeRematchUnavailable");
            return;
        }

        using var operation = BeginOperation(Work.Preview);
        using var failureScope = _failureDiagnostics?.BeginScope();
        var ct = operation.Token;
        var fileName = Path.GetFileName(primary.OriginalPath);
        try
        {
            StatusMessage = UiText.Format("HomeRematching", fileName);
            var options = CreateRematchOptions(review, primary.OriginalPath);
            var outputRoot = review.Configuration.RootFor(primary.OriginalPath);
            var paths = new List<string> { primary.OriginalPath };
            FileOrganizationPlan rematch;
            if (previewService is IOptionsRenamePreviewService operationPreview)
            {
                rematch = await operationPreview.PreviewPlanAsync(
                    paths, pattern, outputRoot, review.Input.Action, options, ct);
            }
            else if (options.Datasource is null)
            {
                rematch = await previewService.PreviewPlanAsync(
                    paths, pattern, outputRoot, review.Input.Action, ct);
            }
            else if (previewService is IDatasourceRenamePreviewService datasourcePreview)
            {
                rematch = await datasourcePreview.PreviewPlanAsync(
                    paths, pattern, outputRoot, review.Input.Action, options.Datasource, ct);
            }
            else
            {
                throw new NotSupportedException(
                    UiText.Format("HomeUnsupportedDatasource", review.Input.Datasource)).Localized();
            }

            if (!operation.IsCurrent || !ReferenceEquals(_review, review) || !HasCurrentReview) return;
            using var transition = new Transition(this);
            var replacement = rematch.Items.FirstOrDefault(item =>
                PathsReferToSameLocation(item.OriginalPath, primary.OriginalPath)) ??
                throw new InvalidOperationException(UiText.Get("HomeRematchSourceMissing")).Localized();
            replacement = review.Configuration.ResolveDestination(replacement);
            var (updatedPlan, resetPaths) = CompanionPlanBuilder.ReplaceReviewedUnit(
                review.Plan, primary, replacement, review.Configuration.IncludeCompanions);
            var validated = ValidatePlanSafety(updatedPlan);
            _review = review with { Plan = validated.Plan };
            RefreshPreviewRows(validated.Plan, resetPaths);
            if (!operation.IsCurrent) return;
            SelectCleanResetUnits(validated.Plan, resetPaths, keepUnchecked: null);
            StatusMessage = replacement switch
            {
                { Success: true, Identity: not null } =>
                    UiText.Format("HomeRematched", fileName),
                { Candidates.Count: > 1 } =>
                    UiText.Format("HomeRematchCandidates", fileName, replacement.Candidates.Count),
                _ =>
                    UiText.Format("HomeRematchReview", fileName)
            };
            StatusMessage = WithSkippedServices(StatusMessage, failureScope);
            PublishPlanOutcome(validated.Plan, StatusMessage, HasSkippedServices(failureScope));
            NotifyReviewStateChanged();
        }
        catch (Exception) when (!operation.IsCurrent)
        {
            // A replacement owns feedback.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Row rematch failed for {FilePath}", primary.OriginalPath);
            StatusMessage = UiText.Format("HomeRematchFailed", fileName, FailureText.Describe(ex));
            _notificationService?.ShowError(StatusMessage);
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveReviewRowUp))]
    private void MoveReviewRowUp(FileItemViewModel? row) => MoveReviewRow(row, -1);

    [RelayCommand(CanExecute = nameof(CanMoveReviewRowDown))]
    private void MoveReviewRowDown(FileItemViewModel? row) => MoveReviewRow(row, 1);

    [RelayCommand(CanExecute = nameof(CanRevealReviewRow))]
    private async Task RevealReviewRowAsync(FileItemViewModel? row)
    {
        var path = FindReviewPair(row)?.CurrentPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        var fileName = Path.GetFileName(path);
        if (!File.Exists(path))
        {
            StatusMessage = UiText.Format("HomeFileGone", fileName);
            _notificationService?.ShowWarning(StatusMessage);
            return;
        }

        bool revealed;
        try
        {
            revealed = FileRevealer is not null
                ? await FileRevealer(path)
#if MEDIAMATH_TESTS
                : false;
#else
                : await FileExplorerService.RevealAsync(path);
#endif
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _logger.LogWarning(ex, "Could not reveal {FilePath} in File Explorer", path);
            revealed = false;
        }

        StatusMessage = revealed
            ? UiText.Format("HomeRevealed", fileName)
            : UiText.Format("HomeRevealFailed", fileName);
        if (!revealed)
            _notificationService?.ShowError(StatusMessage);
    }

    /// <summary>Gets the row-menu actions that are available for one paired row right now.</summary>
    internal RowActionAvailability GetRowActionAvailability(PairedReviewItemViewModel pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var anchor = pair.Source ?? pair.Review;
        return new RowActionAvailability(
            EditMatch: CanEditReviewedMatch(pair.Review),
            EditDestination: CanEditRowDestination(pair.Review),
            Rematch: CanRematchRow(pair.Review),
            MoveUp: CanMoveReviewRow(anchor, -1),
            MoveDown: CanMoveReviewRow(anchor, 1),
            Reveal: CanRevealReviewRow(anchor),
            Remove: RemoveSelectedCommand.CanExecute(pair.Key));
    }

    private PairedReviewItemViewModel? FindReviewPair(FileItemViewModel? row) =>
        row is null
            ? null
            : PairedReviewRows.FirstOrDefault(pair =>
                ReferenceEquals(pair.Source, row) || ReferenceEquals(pair.Review, row));

    private bool CanEditReviewedMatch(FileItemViewModel? row) =>
        row is { IsCompleted: false } &&
        CanStart &&
        _previewService is IMatchSelectionPreviewService &&
        TryResolveRecoveryTarget(row, out var primary) &&
        (primary.Candidates is { Count: > 0 } ||
         primary.Identity is not null ||
         _matchingPipeline is IManualMatchSearchPipeline);

    // Only the primary file owns the proposed name; companions follow it on expansion.
    private bool CanEditRowDestination(FileItemViewModel? row) =>
        row is { IsCompleted: false } &&
        CanStart &&
        TryResolveRecoveryTarget(row, out var primary) &&
        PathsReferToSameLocation(primary.OriginalPath, row.FilePath) &&
        primary.Identity is not null &&
        !IsSkipped(primary);

    private bool CanRematchRow(FileItemViewModel? row) =>
        row is { IsCompleted: false } &&
        CanStart &&
        _previewService is not null &&
        _review is { } review &&
        TryResolveRecoveryTarget(row, out var primary) &&
        review.Configuration.Patterns.ContainsKey(primary.OriginalPath);

    private bool CanMoveReviewRowUp(FileItemViewModel? row) => CanMoveReviewRow(row, -1);

    private bool CanMoveReviewRowDown(FileItemViewModel? row) => CanMoveReviewRow(row, 1);

    // A filtered list hides neighbours, so reorder only in the complete list.
    private bool CanMoveReviewRow(FileItemViewModel? row, int offset) =>
        CanStart && IsAllReviewFilter && TryGetMoveTarget(row, offset, out _, out _);

    private bool CanRevealReviewRow(FileItemViewModel? row) =>
        !string.IsNullOrWhiteSpace(FindReviewPair(row)?.CurrentPath);

    // Rows are ordered by source, so only sourced rows move, and only past another sourced row.
    private bool TryGetMoveTarget(FileItemViewModel? row, int offset, out int from, out int to)
    {
        from = to = -1;
        if (FindReviewPair(row) is not { Source: { } source } pair)
            return false;
        var index = PairedReviewRows.IndexOf(pair);
        var neighbourIndex = index + offset;
        if (index < 0 || neighbourIndex < 0 || neighbourIndex >= PairedReviewRows.Count ||
            PairedReviewRows[neighbourIndex].Source is not { } neighbour)
        {
            return false;
        }

        from = OriginalFiles.IndexOf(source);
        to = OriginalFiles.IndexOf(neighbour);
        return from >= 0 && to >= 0;
    }

    private void MoveReviewRow(FileItemViewModel? row, int offset)
    {
        if (!CanStart || !IsAllReviewFilter || !TryGetMoveTarget(row, offset, out var from, out var to)) return;
        using var transition = new Transition(this);
        var moved = OriginalFiles[from];
        OriginalFiles.Move(from, to);
        if (_review is { } review && HasCurrentReview)
        {
            // Keep the reviewed plan in the order shown, then revalidate it without
            // resetting any row's inclusion. Apply still requires the usual review.
            var validated = ValidatePlanSafety(OrderPlanBySources(review.Plan));
            _review = review with { Plan = validated.Plan };
            RefreshPreviewRows(
                validated.Plan,
                new HashSet<string>(OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal));
            if (!HasCurrentReview && RevokePreview())
                UpdateStatusMessage();
            NotifyReviewStateChanged();
        }

        StatusMessage = offset < 0
            ? UiText.Format("HomeMovedUp", moved.OriginalFileName)
            : UiText.Format("HomeMovedDown", moved.OriginalFileName);
    }

    private FileOrganizationPlan OrderPlanBySources(FileOrganizationPlan plan)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var sourceOrder = new Dictionary<string, int>(comparer);
        for (var index = 0; index < OriginalFiles.Count; index++)
            sourceOrder.TryAdd(OriginalFiles[index].FilePath, index);
        var paths = plan.Items.Select(item => item.OriginalPath).ToArray();
        var ordered = plan.Items
            .Select((item, index) => (Item: item, Index: index))
            .GroupBy(entry => entry.Item.UnitId != Guid.Empty
                ? entry.Item.UnitId.ToString()
                : CompanionFileMatcher.FindOwningPrimary(entry.Item.OriginalPath, paths) ??
                  entry.Item.OriginalPath,
                comparer)
            .OrderBy(unit => unit
                .Select(entry => sourceOrder.GetValueOrDefault(entry.Item.OriginalPath, int.MaxValue))
                .Min())
            .ThenBy(unit => unit.Min(entry => entry.Index))
            .SelectMany(unit => unit.Select(entry => entry.Item))
            .ToList();
        return plan with { Items = ordered };
    }

    // Companion names follow their primary, so a companion row edits the primary's name.
    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private async Task EditDestinationFileNameAsync(FileItemViewModel? row)
    {
        if (!CanStart || row is null || !CanResolveReviewedConflict(row) ||
            FindPrimaryRow(row) is not { } primaryRow)
        {
            return;
        }

        var review = _review;
        var fileName = DestinationFileNameEditor is not null
            ? await DestinationFileNameEditor(primaryRow)
            : await PromptForDestinationFileNameAsync(primaryRow);
        if (fileName is not null && ReferenceEquals(_review, review))
            UpdateReviewedDestination(primaryRow, fileName, primaryRow.PreviewDestinationFolder);
    }

    // The whole unit moves; each companion keeps its own suffix after the primary's name.
    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private async Task ChooseDestinationFolderAsync(FileItemViewModel? row)
    {
        if (!CanStart || row is null || !CanResolveReviewedConflict(row)) return;
        var review = _review;
        var folder = DestinationFolderSelector is not null
            ? await DestinationFolderSelector(row)
            : await PromptForDestinationFolderAsync(row);
        if (folder is not null && ReferenceEquals(_review, review) &&
            FindPrimaryRow(row) is { } primaryRow)
        {
            UpdateReviewedDestination(primaryRow, primaryRow.PreviewDestinationFileName, folder);
        }
    }

    private FileItemViewModel? FindPrimaryRow(FileItemViewModel row) =>
        TryResolveRecoveryTarget(row, out var primary)
            ? MatchedFiles.FirstOrDefault(candidate =>
                PathsReferToSameLocation(candidate.FilePath, primary.OriginalPath))
            : null;

    [RelayCommand(CanExecute = nameof(CanResolveReviewedConflict))]
    private void SkipReviewedUnit(FileItemViewModel? row)
    {
        if (!CanStart || row is null ||
            _review is not { } review ||
            !TryResolveRecoveryTarget(row, out var primary))
        {
            return;
        }

        using var transition = new Transition(this);
        var plan = MarkUnitSkipped(review.Plan, primary);
        _review = plan.Items.All(IsSkipped) ? null : review with { Plan = plan };
        RefreshPreviewRows(plan, UnitPaths(plan, primary));
        StatusMessage =
            UiText.Format("HomeSkippedUnit", Path.GetFileName(primary.OriginalPath));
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
        if (row is null || !CanStart || !CanResolveReviewedConflict(row))
            return;

        using var operation = BeginOperation(Work.Conflict);
        BatchProgress.IsRunning = true;
        BatchProgress.Update(1, 0, 0, row.DisplayDestinationFileName);
        try
        {
            var result = await ResolveReviewedConflictAsync(row, ConflictResolution.Replace, operation.Token);
            if (result == ConflictReviewResult.Resolved && operation.IsCurrent)
            {
                BatchProgress.Update(1, 1, 0, null);
                StatusMessage =
                    UiText.Get("HomeReplacementReviewed");
                _notificationService?.ShowWarning(StatusMessage);
            }
        }
        catch (OperationCanceledException)
        {
            if (!operation.IsCurrent)
                return;
            StatusMessage = UiText.Get("HomeReplacementReviewCancelled");
            _notificationService?.ShowInfo(StatusMessage);
        }
        finally
        {
            if (operation.IsCurrent)
                BatchProgress.IsRunning = false;
        }
    }

    /// <summary>Applies the selected batch policy to every currently unresolved conflict.</summary>
    [RelayCommand(CanExecute = nameof(CanApplyBatchConflictPolicy))]
    public async Task ApplyBatchConflictPolicyAsync()
    {
        if (!CanStart || !CanApplyBatchConflictPolicy)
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

        using var operation = BeginOperation(Work.Conflict);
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
                operation.Token.ThrowIfCancellationRequested();
                if (!TryResolveRecoveryTarget(row, out var primary))
                    continue;
                var unitKey = primary.UnitId == Guid.Empty
                    ? $"path:{Path.GetFullPath(primary.OriginalPath)}"
                    : $"unit:{primary.UnitId:N}";
                if (resolvedUnits.Add(unitKey))
                {
                    var result = await ResolveReviewedConflictAsync(row, policy, operation.Token);
                    if (result == ConflictReviewResult.Superseded || !operation.IsCurrent)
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
            if (!operation.IsCurrent)
                return;
            StatusMessage = UiText.Get("HomeConflictReviewCancelled");
            _notificationService?.ShowInfo(StatusMessage);
        }
        finally
        {
            if (operation.IsCurrent)
                BatchProgress.IsRunning = false;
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
                UiText.Get("HomeAskPolicy");
            OnPropertyChanged(nameof(ApplyConflictPolicyLabel));
            OnPropertyChanged(nameof(CanApplyBatchConflictPolicy));
            ApplyBatchConflictPolicyCommand.NotifyCanExecuteChanged();
            return Task.CompletedTask;
        }

        StatusMessage =
            UiText.Format("HomePolicyReady", SelectedConflictPolicyLabel);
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
        if (row is null ||
            _review is not { } review ||
            !TryResolveRecoveryTarget(row, out var primary))
        {
            return ConflictReviewResult.Blocked;
        }

        var plan = review.Plan;
        bool IsCurrentPlan() => ReferenceEquals(_review, review) && HasCurrentReview;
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
                if (!IsCurrentPlan())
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
                        if (!IsCurrentPlan())
                            return ConflictReviewResult.Superseded;
                        ct.ThrowIfCancellationRequested();
                        sourceHash = await _checksumService
                            .ComputeAsync(
                                item.OriginalPath,
                                ChecksumAlgorithm.Sha256,
                                ct: ct);
                        if (!IsCurrentPlan())
                            return ConflictReviewResult.Superseded;
                        ct.ThrowIfCancellationRequested();
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (!IsCurrentPlan())
                            return ConflictReviewResult.Superseded;
                        _logger.LogWarning(
                            ex,
                            "Replacement evidence could not be captured for {Destination}",
                            item.NewPath);
                        StatusMessage =
                            UiText.Format("HomeReplaceBlocked", Path.GetFileName(item.NewPath));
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
        if (!IsCurrentPlan())
            return ConflictReviewResult.Superseded;
        ct.ThrowIfCancellationRequested();
        using var transition = new Transition(this);
        _review = review with { Plan = validated.Plan };
        RefreshPreviewRows(validated.Plan, UnitPaths(validated.Plan, primary));
        if (!HasCurrentReview)
            return ConflictReviewResult.Superseded;
        var unitResolved = UnitItems(validated.Plan, primary)
            .All(item => item.Success || IsSkipped(item));
        if (!unitResolved)
        {
            StatusMessage =
                UiText.Format("HomeConflictUnresolved", Path.GetFileName(primary.OriginalPath));
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return ConflictReviewResult.Blocked;
        }

        StatusMessage = policy switch
        {
            ConflictResolution.AutoNumber =>
                UiText.Get("HomeConflictNumbered"),
            ConflictResolution.Replace =>
                UiText.Get("HomeConflictReplacement"),
            ConflictResolution.Skip =>
                UiText.Get("HomeConflictSkipped"),
            _ => UiText.Get("HomeConflictRemains")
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
        bool providerIdOnly,
        bool suggest = false)
    {
        if (!CanStart) return;
        if (row is null ||
            !TryResolveRecoveryTarget(row, out var primary) ||
            _review is not { } review ||
            _previewService is not IMatchSelectionPreviewService selectionPreview ||
            !review.Configuration.Patterns.TryGetValue(primary.OriginalPath, out var pattern))
        {
            StatusMessage = UiText.Get("HomeRecoveryUnavailable");
            return;
        }

        var candidates = primary.Candidates ??
            (primary.Identity is null
                ? Array.Empty<MatchIdentity>()
                : [primary.Identity]);
        using var operation = BeginOperation(Work.Preview);
        using var failureScope = _failureDiagnostics?.BeginScope();
        var ct = operation.Token;

        try
        {
            var selection = await (suggest
                    ? SuggestMatchSelectionAsync(primary, operation, failureScope)
                    : SelectMatchSelectionAsync(
                        primary.OriginalPath,
                        candidates,
                        primary.MediaType,
                        ct,
                        providerIdOnly))
                .ConfigureAwait(true);
            if (!operation.IsCurrent || selection is null) return;

            var configuration = review.Configuration;
            if (selection.Selection.MediaType is { } selectedType &&
                (selectedType == MediaType.Movie) != (primary.MediaType == MediaType.Movie))
            {
                // A suggestion can turn a supposed movie into an episode, which has its own pattern and folder.
                configuration = configuration.With(
                    primary.OriginalPath,
                    await GetPreviewConfigurationAsync(
                        new[] { primary.OriginalPath }, review.Input.Preset, ct, selectedType).ConfigureAwait(true));
                pattern = configuration.Patterns[primary.OriginalPath];
            }

            var exactPreview = await selectionPreview
                .PreviewSelectedAsync(
                    primary.OriginalPath,
                    selection.Selection,
                    pattern,
                    configuration.RootFor(primary.OriginalPath),
                    ct)
                .ConfigureAwait(true);
            if (!operation.IsCurrent || !ReferenceEquals(_review, review) || !HasCurrentReview) return;
            exactPreview = configuration.ResolveDestination(exactPreview);
            var propagatedPreviews = new List<(FileOrganizationResult Target, FileOrganizationResult Preview)>();
            if (selection.ApplySeriesChoice &&
                exactPreview.Success &&
                exactPreview.Identity is { } selectedIdentity)
            {
                // Preview every compatible row before publishing: never hold a transition across an await.
                foreach (var target in review.Plan.Items
                             .Where(item => CanPropagateSeriesSelection(
                                 review.Plan,
                                 primary,
                                 item,
                                 selection.Selection,
                                 selectedIdentity))
                             .ToList())
                {
                    if (!review.Configuration.Patterns.TryGetValue(target.OriginalPath, out var targetPattern))
                        continue;
                    var propagated = await selectionPreview
                        .PreviewSelectedAsync(
                            target.OriginalPath,
                            selection.Selection,
                            targetPattern,
                            review.Configuration.RootFor(target.OriginalPath),
                            ct)
                        .ConfigureAwait(true);
                    if (!operation.IsCurrent || !ReferenceEquals(_review, review) || !HasCurrentReview) return;
                    propagated = review.Configuration.ResolveDestination(propagated);
                    if (propagated.Success &&
                        propagated.Identity is not null &&
                        !string.IsNullOrWhiteSpace(propagated.NewPath) &&
                        PathsReferToSameLocation(propagated.OriginalPath, target.OriginalPath))
                    {
                        propagatedPreviews.Add((target, propagated));
                    }
                }
            }

            using var transition = new Transition(this);
            if (!exactPreview.Success ||
                !PathsReferToSameLocation(exactPreview.OriginalPath, primary.OriginalPath) ||
                exactPreview.Identity is null ||
                string.IsNullOrWhiteSpace(exactPreview.NewPath))
            {
                var error = SafeNamingAdjustment.FirstBlockingWarning(exactPreview.Warnings) is { } warning
                    ? DisplayWarning(warning) : UiText.Get("HomeNoExactMatch");
                StatusMessage = WithSkippedServices(
                    UiText.Format("HomeIdPreviewFailed", error), failureScope);
                _notificationService?.ShowError(StatusMessage);
                return;
            }

            var (updatedPlan, resetPaths) = CompanionPlanBuilder.ReplaceReviewedUnit(
                review.Plan,
                primary,
                exactPreview,
                review.Configuration.IncludeCompanions);
            var allResetPaths = new HashSet<string>(
                resetPaths,
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var (target, propagated) in propagatedPreviews)
            {
                var targetReplacement = CompanionPlanBuilder.ReplaceReviewedUnit(
                    updatedPlan, target, propagated, review.Configuration.IncludeCompanions);
                updatedPlan = targetReplacement.Plan;
                allResetPaths.UnionWith(targetReplacement.ResetPaths);
            }

            var validated = ValidatePlanSafety(updatedPlan);
            var keepUnchecked = ReadyUncheckedPaths(allResetPaths.Where(path => !resetPaths.Contains(path)));
            // A match chosen by hand is no longer one of the episodes sent from the Episodes panel.
            _review = review with { Plan = validated.Plan, Configuration = configuration, Alignment = null };
            RefreshPreviewRows(validated.Plan, allResetPaths);
            if (!operation.IsCurrent) return;
            // An AI suggestion is only a proposal; the user still checks what is renamed.
            if (!suggest)
                SelectCleanResetUnits(validated.Plan, allResetPaths, keepUnchecked);
            StatusMessage =
                propagatedPreviews.Count > 0
                    ? UiText.Format("HomeSeriesChoiceApplied", propagatedPreviews.Count + 1)
                    : providerIdOnly
                    ? UiText.Format("HomeMatchedId", Path.GetFileName(primary.OriginalPath))
                    : UiText.Format("HomeMatchSelected", Path.GetFileName(primary.OriginalPath));
            StatusMessage = WithSkippedServices(StatusMessage, failureScope);
            PublishPlanOutcome(validated.Plan, StatusMessage, HasSkippedServices(failureScope));
            NotifyReviewStateChanged();
        }
        catch (Exception) when (!operation.IsCurrent)
        {
            // A replacement owns feedback, including any open dialog's late result.
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Provider ID recovery failed for {FilePath}",
                primary.OriginalPath);
            StatusMessage = UiText.Format("HomeIdPreviewFailed", FailureText.Describe(ex));
            _notificationService?.ShowError(StatusMessage);
        }
    }

    private bool CanChooseMatch(FileItemViewModel? row) =>
        row is not null &&
        !row.IsMatched &&
        !IsProcessing &&
        _previewService is IMatchSelectionPreviewService &&
        TryResolveRecoveryTarget(row, out var primary) &&
        primary.Candidates is { Count: > 0 };

    private bool CanSuggestMatch(FileItemViewModel? row) =>
        row is { CanSuggestMatch: true } &&
        !IsProcessing &&
        _matchSuggestionService is not null &&
        _previewService is IMatchSelectionPreviewService &&
        TryResolveRecoveryTarget(row, out _);

    /// <summary>Offers suggestions when an AI service is set up, which Settings may have changed.</summary>
    public async Task RefreshSuggestionServiceAsync()
    {
        if (_settingsRepository is null || _matchSuggestionService is null) return;
        try
        {
            SetSuggestionServiceReady(await _settingsRepository.LoadAsync().ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The AI service settings could not be read");
        }
    }

    private void SetSuggestionServiceReady(AppSettings settings)
    {
        _isSuggestionServiceReady =
            _matchSuggestionService is not null && settings.LlmSettings.GetDestination() is not null;
        foreach (var row in MatchedFiles)
            row.IsSuggestionServiceReady = _isSuggestionServiceReady;
        SuggestMatchCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Asks the AI service about one file and lets the user review what the metadata providers
    /// confirmed. Returns <see langword="null"/>, with a message, when there is nothing to review.
    /// </summary>
    private async Task<ReviewedMatchSelection?> SuggestMatchSelectionAsync(
        FileOrganizationResult primary,
        Operation operation,
        IProviderFailureScope? failureScope)
    {
        var ct = operation.Token;
        var fileName = Path.GetFileName(primary.OriginalPath);
        var previousStatus = StatusMessage;
        var configuration = (await _settingsRepository!.LoadAsync(ct).ConfigureAwait(true)).LlmSettings;
        if (!operation.IsCurrent) return null;
        if (configuration.GetDestination() is not { } destination)
        {
            await RefreshSuggestionServiceAsync().ConfigureAwait(true);
            if (operation.IsCurrent) ReportSuggestionProblem(UiText.Get("SuggestNotSetUp"));
            return null;
        }

        if (!configuration.Allows(destination))
        {
            var consent = await (SuggestionConsentPrompt ?? AskToSendFileNameAsync)(fileName, destination)
                .ConfigureAwait(true);
            if (!operation.IsCurrent || !consent.Send) return null;
            if (consent.Remember)
                await RememberConsentAsync(destination).ConfigureAwait(true);
        }

        MatchSuggestionResult result;
        var asking = UiText.Format("SuggestAsking", destination.ServiceName, fileName);
        StatusMessage = asking;
        try
        {
            result = await _matchSuggestionService!
                .SuggestAsync(primary.OriginalPath, destination, ct).ConfigureAwait(true);
        }
        catch (LlmServiceException ex) when (operation.IsCurrent)
        {
            _logger.LogWarning(ex, "{Service} suggested nothing: {Problem}", destination.ServiceName, ex.Problem);
            ReportSuggestionProblem(SuggestionText.Describe(ex, destination, configuration));
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && operation.IsCurrent)
        {
            _logger.LogError(ex, "Asking {Service} for a match failed", destination.ServiceName);
            ReportSuggestionProblem(UiText.Format("SuggestFailed", FailureText.Describe(ex)));
            return null;
        }

        if (!operation.IsCurrent) return null;
        if (result.Matches.Count == 0)
        {
            var titles = string.Join(", ", result.SuggestedTitles);
            var message = result switch
            {
                { SuggestedTitles.Count: 0 } =>
                    UiText.Format("SuggestNoIdea", result.ServiceName, fileName),
                { CouldNotCheck: true } =>
                    UiText.Format("SuggestCouldNotCheck", result.ServiceName, titles),
                _ => UiText.Format("SuggestNotConfirmed", result.ServiceName, titles)
            };
            ReportSuggestionProblem(WithSkippedServices(message, failureScope));
            return null;
        }

        StatusMessage = previousStatus;
        return await ShowReviewedMatchSelectionDialogAsync(
            primary.OriginalPath,
            fileName,
            result.Matches.Select(identity => ToMatchSuggestion(identity) with { Identity = identity }),
            primary.MediaType,
            suggestedBy: result.ServiceName).ConfigureAwait(true);
    }

    private void ReportSuggestionProblem(string message)
    {
        StatusMessage = message;
        _notificationService?.ShowWarning(message);
    }

    private async Task RememberConsentAsync(LlmDestination destination)
    {
        try
        {
            await _settingsRepository!.UpdateAsync(
                settings => settings.LlmSettings.AllowedDestination = destination.ConsentKey).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // This file was still approved; the next one asks again.
            _logger.LogWarning(ex, "The consent for {Service} could not be saved", destination.ServiceName);
        }
    }

    private bool CanResolveReviewedConflict(FileItemViewModel? row) =>
        row is not null &&
        row.CanResolveConflict &&
        !IsProcessing &&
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
        return _review is { } review && HasCurrentReview && MatchedFiles.Contains(row) &&
            TryResolveRecoveryTarget(review.Plan, row.FilePath, out primary);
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

    private void RefreshPreviewRows(
        FileOrganizationPlan plan,
        IReadOnlySet<string>? resetPaths,
        CancellationToken ct = default)
    {
        using var transition = new Transition(this);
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
            row.IsSuggestionServiceReady = _isSuggestionServiceReady;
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
            ct.ThrowIfCancellationRequested();
            var desired = orderedRows[index];
            // An earlier row may already have been unchecked by a collection observer.
            if (initialSelection is not null)
                desired.IsSelected = initialSelection.Contains(desired.FilePath) &&
                    (desired.UnitId == Guid.Empty ||
                     !MatchedFiles.Any(row => row.UnitId == desired.UnitId && row != desired && !row.IsSelected));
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

#if MEDIAMATH_TESTS
    /// <summary>
    /// Runs queued conflict comparison results on the caller, the test's emulated UI
    /// thread, until no comparison or review refresh remains.
    /// </summary>
    public async Task WaitForConflictComparisonsAsync()
    {
        var comparisons = new HashSet<Task>();
        while (true)
        {
            Action? work;
            Task queued;
            lock (_conflictComparisonTaskGate)
            {
                comparisons.UnionWith(_conflictComparisonTasks);
                if (!_testUiWork.TryDequeue(out work))
                {
                    if (_conflictComparisonTasks.Count == 0)
                        break;
                    if (_testUiWorkQueued.Task.IsCompleted)
                        _testUiWorkQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                queued = _testUiWorkQueued.Task;
            }

            if (work is not null)
                work();
            else
                await queued;
        }

        // Surface comparison failures, as the app build's wait does.
        await Task.WhenAll(comparisons);
    }
#else
    /// <summary>Waits for currently queued conflict comparison metadata.</summary>
    public Task WaitForConflictComparisonsAsync() =>
        Task.WhenAll(GetPendingConflictComparisonTasks());
#endif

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
#if MEDIAMATH_TESTS
                    // Queued with the removal, so a waiter always finds tracked work or this refresh.
                    PostToTestUi(NotifyReviewStateChanged);
#endif
                }
#if !MEDIAMATH_TESTS
                Enqueue(NotifyReviewStateChanged);
#endif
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
            return string.Empty;

        string? size;
        try
        {
            size = await Task.Run(() =>
            {
                var file = new FileInfo(path);
                return file.Exists
                    ? FileItemViewModel.FormatFileSize(file.Length)
                    : null;
            });
        }
        catch (Exception ex) when (ex is
            IOException or
            UnauthorizedAccessException or
            ArgumentException or
            NotSupportedException)
        {
            size = null;
        }

        string? resolution = null;
        if (_mediaInfoService is not null && size is not null)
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

        // Unknown details are left out instead of filling the card with placeholders.
        return string.Join(" · ", new[] { size, resolution }.Where(value => value is not null));
    }

    /// <summary>
    /// Replaces a unit primary's reviewed destination safely and resets approval for its full unit.
    /// Companion rows are rejected: each companion follows the primary under its own suffixed name.
    /// </summary>
    public bool UpdateReviewedDestination(
        FileItemViewModel row,
        string fileName,
        string folder)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!CanStart || _review is not { } review ||
            !TryResolveRecoveryTarget(row, out var primary) ||
            !PathsReferToSameLocation(primary.OriginalPath, row.FilePath) ||
            primary.Identity is null)
        {
            return false;
        }

        using var transition = new Transition(this);
        var validationError = DestinationFileNameValidator.Validate(review.Plan, primary, fileName, folder);
        if (!string.IsNullOrWhiteSpace(validationError))
        {
            var failed = MarkUnitFailed(
                review.Plan,
                primary,
                validationError);
            _review = review with { Plan = failed };
            RefreshPreviewRows(failed, UnitPaths(failed, primary));
            StatusMessage = DisplayWarning(validationError);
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
        var (updatedPlan, resetPaths) = CompanionPlanBuilder.ReplaceReviewedUnit(
            review.Plan,
            primary,
            replacement,
            review.Configuration.IncludeCompanions);
        var validated = ValidatePlanSafety(updatedPlan);
        _review = review with { Plan = validated.Plan };
        RefreshPreviewRows(validated.Plan, resetPaths);
        // A unit placeholder only points at a sibling, so report the error of the row that owns it.
        var updatedUnit = UnitItems(validated.Plan, replacement)
            .Select(item => item with { Warnings = item.Warnings.Where(value => !IsUnitPlaceholder(value)).ToList() })
            .ToList();
        if (updatedUnit.Any(item => !item.Success))
        {
            var warning = SafeNamingAdjustment.FirstBlockingWarning(
                updatedUnit.SelectMany(item => item.Warnings));
            StatusMessage = UiText.Format("HomeDestinationReview",
                warning is null ? UiText.Get("HomeResolveConflict") : DisplayWarning(warning));
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return false;
        }

        StatusMessage = UiText.Get("HomeDestinationUpdated");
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
        if (_review is not { } review ||
            !TryResolveRecoveryTarget(row, out var primary) ||
            !PathsReferToSameLocation(primary.OriginalPath, row.FilePath))
        {
            return UiText.Get("HomeDestinationUnavailable");
        }

        return DisplayWarning(DestinationFileNameValidator.Validate(
            review.Plan,
            primary,
            fileName,
            folder ?? row.PreviewDestinationFolder));
    }

    /// <summary>
    /// Finds a free name for a colliding edit under the Auto-number rules, or null when the name
    /// is free or cannot be made valid. Nothing changes until the edit is confirmed and revalidated.
    /// </summary>
    public string? SuggestAvailableDestinationFileName(FileItemViewModel row, string fileName) =>
        _review is { } review &&
        TryResolveRecoveryTarget(row, out var primary) &&
        PathsReferToSameLocation(primary.OriginalPath, row.FilePath)
            ? ConflictResolutionService.SuggestAvailableFileName(
                review.Plan, primary, fileName, row.PreviewDestinationFolder)
            : null;

    internal static string DisplayWarning(string warning)
    {
        var separator = warning.IndexOf(": ", StringComparison.Ordinal);
        if (separator >= 0)
        {
            var detail = warning[(separator + 2)..];
            return warning[..separator] switch
            {
                "Reviewed source is missing" => UiText.Format("HomeMissingSource", detail),
                "Reviewed replacement destination is missing or lacks safety evidence" => UiText.Format("HomeMissingEvidence", detail),
                "Destination is a directory" => UiText.Format("HomeDestinationDirectory", detail),
                "Destination conflicts with another source" => UiText.Format("HomeSourceConflict", detail),
                "Destination already exists" => UiText.Format("HomeDestinationExists", detail),
                "Destination conflicts with another reviewed row" => UiText.Format("HomeRowConflict", detail),
                "Destination is outside the reviewed output root" => UiText.Format("HomeOutsideRoot", detail),
                "This filename is already used by another planned destination" => UiText.Format("HomePlannedFilename", detail),
                "A directory already uses this destination name" => UiText.Format("HomeDirectoryName", detail),
                "This filename already exists" => UiText.Format("HomeFilenameExists", detail),
                _ => ExpressionEditorViewModel.LocalizeDiagnostic(warning)
            };
        }

        return warning switch
        {
            UnitConflictWarning => UiText.Get("HomeUnitConflict"),
            "Destination paths must be absolute." => UiText.Get("HomeAbsolutePaths"),
            "Enter a destination filename." => UiText.Get("HomeEnterFilename"),
            "Use only a filename, not a path." => UiText.Get("HomeFilenameOnly"),
            "Choose a valid destination folder." => UiText.Get("HomeValidFolder"),
            "Destination is required." => UiText.Get("HomeDestinationRequired"),
            "Pattern produced an empty destination filename." => UiText.Get("HomeEmptyFilename"),
            UnitNotValidatedWarning => UiText.Get("HomeUnitNotValidated"),
            "The reviewed unit could not be applied." or
            "Skipped because plan preflight failed." => UiText.Get("HomeUnitNotApplied"),
            _ => ExpressionEditorViewModel.LocalizeDiagnostic(warning)
        };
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
                    ? WithValidationFailure(item, ReferenceEquals(item, primary) ? warning : UnitConflictWarning)
                    : item)
                .ToList()
        };

    private static FileOrganizationResult WithValidationFailure(FileOrganizationResult item, string warning) =>
        item with
        {
            Warnings = item.Warnings.Contains(warning) ? item.Warnings : item.Warnings.Append(warning).ToArray(),
            Success = false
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

    private static bool IsUnitPlaceholder(string warning) =>
        warning is UnitConflictWarning or UnitNotValidatedWarning;

    // Validation results are recomputed for every replacement; companions copy what remains.
    private static IReadOnlyList<string> RemoveSafetyWarnings(
        IReadOnlyList<string> warnings) =>
        warnings
            .Where(warning =>
                !IsUnitPlaceholder(warning) &&
                !warning.StartsWith(MissingSourcePrefix, StringComparison.Ordinal) &&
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
                errors[item.OriginalPath] = MissingSourcePrefix + item.OriginalPath;
            else if (item.ConflictResolution == ConflictResolution.Replace &&
                (string.IsNullOrWhiteSpace(item.ExistingDestinationSha256) ||
                 string.IsNullOrWhiteSpace(item.ReviewedSourceSha256) ||
                 !File.Exists(item.NewPath)))
                errors[item.OriginalPath] =
                    $"Reviewed replacement destination is missing or lacks safety evidence: {item.NewPath}";
            else if (!TryValidateDestination(
                plan.RootFor(item),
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

        // Block the whole unit, but only the affected row owns its error. Siblings report a
        // destination conflict only when the unit has one; a missing source is not one.
        var unitWarnings = plan.Items
            .Where(item => item.UnitId != Guid.Empty && errors.ContainsKey(item.OriginalPath))
            .GroupBy(item => item.UnitId)
            .ToDictionary(
                unit => unit.Key,
                unit => unit.All(item =>
                    errors[item.OriginalPath].StartsWith(MissingSourcePrefix, StringComparison.Ordinal))
                    ? UnitNotValidatedWarning
                    : UnitConflictWarning);
        var validated = plan.Items
            .Select(item =>
                errors.TryGetValue(item.OriginalPath, out var warning) ||
                unitWarnings.TryGetValue(item.UnitId, out warning)
                    ? WithValidationFailure(item, warning)
                    : item)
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

    private static bool HasSkippedServices(IProviderFailureScope? scope) =>
        scope?.SkippedProviders is { Count: > 0 };

    private static string WithSkippedServices(string message, IProviderFailureScope? scope) =>
        scope?.SkippedProviders is { Count: > 0 } skipped
            ? $"{message} {UiText.Format("HomeServicesSkipped", string.Join(", ", skipped))}"
            : message;

    private void PublishPlanOutcome(
        FileOrganizationPlan plan,
        string contextualMessage,
        bool hasSkippedServices = false)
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
        else if (reviewCount > 0 || hasSkippedServices)
            _notificationService?.ShowWarning(contextualMessage);
        else if (validCount > 0)
            _notificationService?.ShowSuccess(contextualMessage);
        else
            _notificationService?.ShowInfo(contextualMessage);
    }

    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private async Task MatchWithDatasourceAsync(string? datasource)
    {
        if (!CanReplaceInput) return;
        var changed = SelectDatasource(datasource);
        if (changed && AutoMatchOnDatasourceSwitch && CanMatchFiles && CanStart)
            await MatchAsync();
    }

    private bool SelectDatasource(string? datasource)
    {
        using var transition = new Transition(this);
        var originalDatasource = datasource ?? "auto";
        var menuItem = _datasourceCatalog.Get(originalDatasource);
        if (menuItem.SelectionValue != "auto" && !menuItem.IsConfigured)
        {
            StatusMessage = PresetEditorViewModel.DatasourceText(menuItem);
            _notificationService?.ShowWarning(StatusMessage);
            if (menuItem.SettingsSection is not null)
                _navigationService?.NavigateTo("settings", menuItem.SettingsSection);
            return false;
        }

        var normalizedDatasource = NormalizeDatasource(originalDatasource);
        PresetDatasourceWarning = string.Empty;
        if (!IsSupportedDatasource(originalDatasource))
        {
            PresetDatasourceWarning =
                UiText.Format("HomeDatasourceGone", originalDatasource);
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

        if (string.IsNullOrEmpty(PresetDatasourceWarning))
        {
            StatusMessage = changed
                ? UiText.Format("HomeDatasourceSelected", label)
                : UiText.Format("HomeDatasourceUnchanged", label);
        }
        return changed;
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
            StatusMessage = UiText.Get("HomeWaitForFormat");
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
                StatusMessage = UiText.Get("HomeExpressionNotSaved");
                _notificationService?.ShowError(StatusMessage);
                return;
            }

            await _settingsRepository.UpdateAsync(
                settings => dialog.ViewModel.SaveToSettings(settings.RenamePatterns));
            InvalidateApprovedPlan();
            StatusMessage =
                UiText.Format("HomeExpressionSaved", dialog.ViewModel.SaveTarget);
            _notificationService?.ShowSuccess(StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = UiText.Get("HomeExpressionFailed");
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
    private async Task RenameAsync()
    {
        var applied = new List<FileOrganizationResult>();
        await ExecuteApprovedPlanAsync(testPlan: false, applied);

        // A server can take a while to answer, so the next rename doesn't wait for it.
        if (applied.Count > 0)
            LibraryRefresh = RefreshLibrariesAsync(applied);
    }

    /// <summary>Gets the library refresh that follows the last rename.</summary>
    internal Task LibraryRefresh { get; private set; } = Task.CompletedTask;

    private async Task RefreshLibrariesAsync(IReadOnlyList<FileOrganizationResult> applied)
    {
        if (_mediaServerRefresher is null)
            return;

        var renameStatus = StatusMessage;
        string message;
        bool succeeded;
        try
        {
            var outcomes = await _mediaServerRefresher.RefreshAsync(applied);
            if (outcomes.Count == 0)
                return;

            succeeded = outcomes.All(outcome => outcome.Success);
            message = MediaServerText.DescribeRefresh(outcomes);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Library refresh after a rename failed");
            succeeded = false;
            message = UiText.Format("HomeLibraryRefreshFailed", FailureText.Describe(ex));
        }

        // Don't replace the status of whatever the user did in the meantime.
        var isLatest = _operation is null && StatusMessage == renameStatus;
        if (isLatest)
            StatusMessage = $"{renameStatus} {message}";
        if (!succeeded)
            _notificationService?.ShowWarning(message);
        else if (isLatest)
            _notificationService?.ShowSuccess(message);
    }

    [RelayCommand(CanExecute = nameof(CanApplyRenames))]
    private Task TestPlanAsync() =>
        ExecuteApprovedPlanAsync(testPlan: true);

    private async Task ExecuteApprovedPlanAsync(
        bool testPlan,
        List<FileOrganizationResult>? applied = null)
    {
        if (!CanStart || !CanApplyRenames || _review is not { } review) return;

        if (_batchService is null)
        {
            StatusMessage = UiText.Get("HomeBatchUnavailable");
            return;
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var selectionVersion = _reviewSelectionVersion;
        var selectedPaths = MatchedFiles
            .Where(file => file.IsSelected)
            .Select(file => file.FilePath)
            .ToHashSet(comparer);
        if (!StillApproved()) return;
        var validation = ValidatePlanSafety(review.Plan);
        if (validation.Changed)
        {
            review = review with { Plan = validation.Plan };
            _review = review;
            var failedPaths = validation.Plan.Items.Where(item => !item.Success)
                .Select(item => item.OriginalPath)
                .ToHashSet(comparer);
            RefreshPreviewRows(validation.Plan, failedPaths);
        }

        var selectedBeforeApply = validation.Plan.Items
            .Where(item => selectedPaths.Contains(item.OriginalPath))
            .ToArray();
        if (selectedBeforeApply.Any(item =>
                !item.Success || string.IsNullOrWhiteSpace(item.NewPath)))
        {
            StatusMessage = testPlan ? UiText.Get("HomeTestBlocked") : UiText.Get("HomeApplyBlocked");
            _notificationService?.ShowError(StatusMessage);
            NotifyReviewStateChanged();
            return;
        }

        var replacementCount = selectedBeforeApply.Count(item =>
            item.ConflictResolution == ConflictResolution.Replace);
        if (!testPlan && replacementCount > 0)
        {
            var confirmed = await (ConfirmReplaceOverride ?? _confirmReplace)(replacementCount);
            if (!CanStart || !ReferenceEquals(_review, review) || !StillApproved())
                return;
            if (!confirmed)
            {
                StatusMessage =
                    UiText.Get("HomeReplaceCancelled");
                _notificationService?.ShowInfo(StatusMessage);
                return;
            }
        }

        using var operation = BeginOperation(Work.Batch);
        if (!StillApproved(operation.Token)) return;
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
                    if (!acceptsProgress || !operation.IsCurrent) return;
                    BatchProgress.Update(p.TotalFiles, p.CompletedFiles, p.FailedFiles, p.CurrentFile);
                    if (!acceptsProgress || !operation.IsCurrent) return;
                    StatusMessage = testPlan
                        ? UiText.Format("HomeTestProgress", p.CompletedFiles + p.FailedFiles, p.TotalFiles)
                        : UiText.Format("HomeRenameProgress", p.CompletedFiles + p.FailedFiles, p.TotalFiles);
                }
            });
        });

        var completedApplication = false;
        var failedApplication = false;
        var dispatched = false;
        BatchJob? job = null;
        try
        {
            BatchProgress.IsRunning = true;
            if (!StillApproved(operation.Token)) return;

            try
            {
                dispatched = true;
                job = await _batchService.ExecuteAsync(approvedPlan, progress, operation.Token);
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

            // The rename must be in History first, so that the added files join its entry.
            var descriptionsSaved = !canTrustCompletedItems ||
                job.Status != BatchStatus.Completed ||
                await SaveDescriptiveFilesAsync(approvedPlan, successfulResults, operation.Token);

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
                        : result.Error ?? (testPlan ? UiText.Get("HomeNotValidated") : UiText.Get("HomeNotApplied"));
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
                var completedPaths = successfulResults.Select(file => file.FilePath).ToHashSet(comparer);
                applied?.AddRange(approvedPlan.Items.Where(item => completedPaths.Contains(item.OriginalPath)));
                var firstCompleted = approvedPlan.Items.FirstOrDefault(item =>
                    PathsReferToSameLocation(item.OriginalPath, successfulResults[0].FilePath));
                SetCompletedBatch(
                    approvedPlan.Id,
                    firstCompleted is null ? approvedPlan.OutputRoot : approvedPlan.RootFor(firstCompleted),
                    successfulResults.Count,
                    _undoService is not null);
                PreserveSourceSelectionIntent();
            }

            if (job.Status == BatchStatus.Failed || job.FailedCount > 0)
                MarkPlanRowsFailed(approvedPlan, job.Files);

            if (approvedPlan.Action == RenameAction.Test)
            {
                StatusMessage = job.Status switch
                {
                    BatchStatus.Completed => HomeWorkflowState.FormatTestPlanResult(job.CompletedCount, job.FailedCount),
                    BatchStatus.Cancelled => UiText.Format("HomeTestCancelled", job.CompletedCount),
                    _ => UiText.Get("HomeTestFailed")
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
                    UiText.Get("HomeNothingToApply"),
                BatchStatus.Completed => UiText.Format("HomeApplied", job.CompletedCount, job.FailedCount),
                BatchStatus.Cancelled => UiText.Format("HomeCancelledAfterApply", job.CompletedCount),
                BatchStatus.Failed => UiText.Get("HomeBatchFailed"),
                _ => UiText.Get("HomeOperationCompleted")
            };

            if (job.Status == BatchStatus.Completed &&
                job.CompletedCount == 0 &&
                job.FailedCount == 0 &&
                job.Files.All(file => file.Status == BatchFileStatus.Skipped))
                _notificationService?.ShowInfo(UiText.Get("HomeNothingToApply"));
            else if (job.Status == BatchStatus.Completed && job.FoldersNotRemoved.Count > 0)
            {
                StatusMessage = UiText.Format("HomeEmptyFoldersNotRemoved", string.Join(", ", job.FoldersNotRemoved));
                _notificationService?.ShowWarning(StatusMessage);
            }
            else if (job.Status == BatchStatus.Completed && job.FailedCount == 0)
                _notificationService?.ShowSuccess(UiText.Format("HomeBatchComplete", job.CompletedCount));
            else if (job.Status == BatchStatus.Completed && job.FailedCount > 0)
                _notificationService?.ShowError(UiText.Format("HomeBatchErrors", job.FailedCount));
            else if (job.Status == BatchStatus.Cancelled)
                _notificationService?.ShowInfo(StatusMessage);
            else if (job.Status == BatchStatus.Failed)
                _notificationService?.ShowError(UiText.Get("HomeBatchNotApplied"));

            if (!descriptionsSaved)
            {
                var warning = UiText.Get("HomeSavedFilesWarning");
                StatusMessage += " " + warning;
                _notificationService?.ShowWarning(warning);
            }
        }
        catch (Exception ex)
        {
            failedApplication = true;
            MarkPlanRowsFailed(approvedPlan, []);
            _logger.LogError(ex, "Batch {Action} failed", approvedPlan.Action);
            StatusMessage = testPlan ? UiText.Format("HomeTestError", FailureText.Describe(ex)) : UiText.Format("HomeRenameError", FailureText.Describe(ex));
            _notificationService?.ShowError(StatusMessage);
        }
        finally
        {
            if (dispatched && approvedPlan.Action != RenameAction.Test && _auditLog is not null &&
                !await GuiRenameAudit.AppendApplyAsync(_auditLog, _logger, approvedPlan, job))
            {
                var warning = UiText.Get("HomeAuditWarning");
                StatusMessage += " " + warning;
                _notificationService?.ShowWarning(warning);
            }
            BatchProgress.IsRunning = false;
            if ((!dispatched || testPlan) && !failedApplication)
            {
                _discardPendingRows |= _review is null;
                NotifyReviewStateChanged();
            }
            else
            {
                InvalidateApprovedPlan(
                    preserveCompletedApplication: completedApplication,
                    failedAction: failedApplication ? approvedPlan.Action : null);
            }
        }

        // A busy/progress observer can even change and restore a checkbox. In
        // that case the next deliberate command, not this one, owns the edit.
        bool StillApproved(CancellationToken ct = default)
        {
            if (!ReferenceEquals(_review, review) || !HasCurrentReview)
            {
                InvalidateApprovedPlan();
                _discardPendingRows = true;
            }
            else if (!ct.IsCancellationRequested &&
                selectionVersion == _reviewSelectionVersion && HasExactReviewSelection(review.Plan) &&
                selectedPaths.SetEquals(MatchedFiles.Where(row => row.IsSelected)
                    .Select(row => row.FilePath)))
            {
                return true;
            }

            StatusMessage = testPlan ? UiText.Get("HomeTestNotStarted") : UiText.Get("HomeApplyNotStarted");
            return false;
        }
    }

    /// <summary>
    /// Saves the NFO files, posters and backgrounds chosen in Settings. A problem here never turns
    /// a finished rename into a failed one.
    /// </summary>
    /// <returns>Whether everything that was chosen went well.</returns>
    private async Task<bool> SaveDescriptiveFilesAsync(
        FileOrganizationPlan plan,
        IReadOnlyList<BatchFileItem> renamed,
        CancellationToken ct)
    {
        if (_postProcessPipeline is null || _settingsRepository is null || renamed.Count == 0)
            return true;

        try
        {
            var actions = (await _settingsRepository.LoadAsync(ct)).SavedFiles.GetActionNames();
            if (actions.Count == 0)
                return true;

            StatusMessage = UiText.Get("HomeSavingFiles");
            var succeeded = true;
            foreach (var file in renamed)
            {
                var item = plan.Items.FirstOrDefault(item =>
                    PathsReferToSameLocation(item.OriginalPath, file.FilePath));
                if (item is null)
                    continue;

                var outcomes = await _postProcessPipeline.ExecuteAsync(
                    item with { NewPath = file.NewPath }, actions, ct);
                succeeded &= outcomes.All(outcome => outcome.Success);
            }

            return succeeded;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save files beside the renamed videos");
            return false;
        }
    }

    private void MarkPlanRowsFailed(
        FileOrganizationPlan plan,
        IReadOnlyList<BatchFileItem> files)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var errors = files.Where(file => file.Status == BatchFileStatus.Failed)
            .ToDictionary(file => file.FilePath, file => file.Error, comparer);
        var unitError = plan.Action == RenameAction.Test
            ? UnitNotValidatedWarning
            : "The reviewed unit could not be applied.";
        var failedItems = plan.Items
            .Where(item => errors.Count == 0 || errors.ContainsKey(item.OriginalPath))
            .ToList();
        foreach (var row in MatchedFiles)
        {
            var planItem = plan.Items.FirstOrDefault(item => comparer.Equals(item.OriginalPath, row.FilePath));
            if (planItem is null ||
                !failedItems.Any(failed =>
                    IsSameUnit(plan, planItem, failed)))
            {
                continue;
            }

            row.UpdateFromPreview(
                WithValidationFailure(planItem, errors.GetValueOrDefault(planItem.OriginalPath) ?? unitError),
                OriginalFiles.FirstOrDefault(source => comparer.Equals(source.FilePath, row.FilePath)),
                row.CanMatchByProviderId,
                resetSelection: true,
                action: plan.Action);
        }
    }

    /// <summary>Alias for backward compatibility with existing tests and XAML.</summary>
    [RelayCommand(CanExecute = nameof(CanApplyRenames))]
    private Task ApplyRenamesAsync() => RenameAsync();

    [RelayCommand]
    private void CancelBatch()
    {
        using var transition = new Transition(this);
        if (_operation is { Kind: Work.Preview or Work.Episodes })
        {
            RevokePreview();
            StatusMessage = UiText.Get("HomePreviewCancelled");
        }
        else if (_operation is { Kind: Work.Batch or Work.Conflict } batch && !batch.Token.IsCancellationRequested)
        {
            batch.Cancel();
            if (batch.IsCurrent)
                StatusMessage = UiText.Get("HomeCancelling");
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndoLast))]
    private async Task UndoLastAsync()
    {
        if (!CanStart) return;
        if (_undoService is null || _completedBatchId is null)
        {
            StatusMessage = UiText.Get("HomeNothingToRevertInBatch");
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
            if (!CanStart || _completedBatchId != completedBatchId) return;
            _logger.LogError(ex, "Undo failed");
            StatusMessage = UiText.Format("HomeUndoError", FailureText.Describe(ex));
            CanUndo = false;
            return;
        }

        if (!CanStart || _completedBatchId != completedBatchId) return;
        if (session is null)
        {
            StatusMessage = UiText.Get("HomeUnsafeRevert");
            CanUndo = false;
            return;
        }

        if (!await (ConfirmUndoSessionOverride ?? _confirmUndoSession)(session))
            return;

        if (!CanStart || _completedBatchId != completedBatchId) return;
        using var operation = BeginOperation(Work.Undo);
        try
        {
            var result = await _undoService.UndoSessionAsync(completedBatchId);
            var auditFailed = _auditLog is not null &&
                !await GuiRenameAudit.AppendUndoAsync(_auditLog, _logger, session, result);
            LastUndoResults.Clear();
            foreach (var entry in result.Entries)
            {
                LastUndoResults.Add(HistoryViewModel.FormatRevertResult(entry, _logger));
            }

            foreach (var entry in result.Entries.Where(entry => entry.Success))
                RestoreCompletedRows(entry.OriginalPath, entry.NewPath);
            if (result.SucceededCount > 0)
                PreserveSourceSelectionIntent();

            StatusMessage = result.Entries.Count == 0
                ? UiText.Get("HomeRevertedNone")
                : HistoryViewModel.FormatUndoSummary(result);
            if (auditFailed)
                StatusMessage += " " + UiText.Get("HomeAuditWarning");
            if (result.NotUndoneCount == 0 && !auditFailed)
                _notificationService?.ShowSuccess(StatusMessage);
            else
                _notificationService?.ShowWarning(StatusMessage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Revert failed");
            StatusMessage = UiText.Format("HomeRevertError", FailureText.Describe(ex));
        }
        finally
        {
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
                throw new IOException(UiText.Get("HomeCannotOpenOutput")).Localized();
            StatusMessage = UiText.Format("HomeOpenedOutput", outputRoot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open completed output folder {OutputRoot}", outputRoot);
            StatusMessage = UiText.Format("HomeOpenFolderError", FailureText.Describe(ex));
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
        if (!CanStart || !CanClearCompleted) return;
        using var transition = new Transition(this);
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
        StatusMessage = UiText.Get("HomeCompletedCleared");
        _notificationService?.Clear();
        NotifyReviewStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private async Task RefreshAsync()
    {
        if (!CanReplaceInput || string.IsNullOrEmpty(SelectedFolder)) return;

        using var operation = BeginOperation(Work.Scan);
        IsScanning = true;
        OriginalFiles.Clear();
        MatchedFiles.Clear();
        StatusMessage = UiText.Get("HomeRefreshing");

        try
        {
            await ScanFolderAsync(SelectedFolder);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Refresh failed");
            StatusMessage = UiText.Format("HomeRefreshError", FailureText.Describe(ex));
        }
        finally
        {
            UpdateStatusMessage();
            IsScanning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private void SortOriginalFiles()
    {
        ReorderOriginalFiles(OriginalFiles.OrderBy(f => f.OriginalFileName).ToList());
    }

    [RelayCommand(CanExecute = nameof(CanEditInput))]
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
        ReorderOriginalFiles(sorted);
    }

    private void ReorderOriginalFiles(IReadOnlyList<FileItemViewModel> sorted)
    {
        if (!CanReplaceInput) return;
        using var transition = new Transition(this);
        for (var index = 0; index < sorted.Count; index++)
            if (!ReferenceEquals(OriginalFiles[index], sorted[index]))
                OriginalFiles.Move(OriginalFiles.IndexOf(sorted[index]), index);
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
        var slots = GetAlignmentSlots();
        var nextSlot = 0;
        var targets = new Dictionary<string, EpisodeTarget>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in OriginalFiles)
        {
            var key = source.RowKey;
            var slot = slots.FindIndex(nextSlot, item => ReferenceEquals(item.Source, source));
            if (slot >= 0)
            {
                AddEpisodesWithoutFile(slot);
                nextSlot = slot + 1;
                if (slots[slot].Target is { } target)
                    targets[key] = target;
            }

            pairedRowIds.Add(source.RowId);
            desired.Add((
                key,
                source,
                reviews.GetValueOrDefault(source.RowId)));
        }

        AddEpisodesWithoutFile(slots.Count);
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

            paired.SetAlignment(
                targets.GetValueOrDefault(item.Key),
                item.Source is not null && slots.Exists(slot => ReferenceEquals(slot.Source, item.Source)));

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
            removed.SetAlignment(null, canMoveSource: false);
        }

        // Re-evaluate surviving pairs too: adding/removing a namesake changes their labels.
        var duplicateNames = PairedReviewRows
            .CountBy(pair => pair.CurrentFileName, comparer)
            .Where(entry => entry.Value > 1)
            .Select(entry => entry.Key)
            .ToHashSet(comparer);
        foreach (var pair in PairedReviewRows)
            pair.HasDuplicateSourceName = duplicateNames.Contains(pair.CurrentFileName);
        SyncVisiblePairedReviewRows();

        void AddEpisodesWithoutFile(int end)
        {
            for (; nextSlot < end; nextSlot++)
            {
                if (slots[nextSlot] is { Source: null, Target: { } target })
                {
                    desired.Add((target.Key, null, null));
                    targets[target.Key] = target;
                }
            }
        }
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

    private HashSet<string> GetSafeInitialSelectionPaths(FileOrganizationPlan plan)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        // Discovery can bring an unchecked subtitle back into its video's review unit.
        // Keep the unit together, but require an explicit review check before applying it.
        var excluded = _hasExplicitSourceSelection
            ? OriginalFiles.Where(row => !row.IsSelected).Select(row => row.FilePath).ToHashSet(comparer)
            : null;
        var safePaths = new HashSet<string>(comparer);
        foreach (var unit in plan.Items.GroupBy(item =>
                     item.UnitId == Guid.Empty
                         ? item.OriginalPath
                         : item.UnitId.ToString()))
        {
            if (unit.All(item =>
                    excluded?.Contains(item.OriginalPath) != true &&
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

    // Rows that were ready but left unchecked; a refresh of their unit must not check them again.
    private HashSet<string> ReadyUncheckedPaths(IEnumerable<string> paths)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var candidates = paths.ToHashSet(comparer);
        return MatchedFiles
            .Where(row => candidates.Contains(row.FilePath) && row.IsReadyPreview && !row.IsSelected)
            .Select(row => row.FilePath)
            .ToHashSet(comparer);
    }

    /// <summary>
    /// Checks the units that a Fix match or rematch just replaced when they are as clean as a
    /// preselected Match result, so the user does not have to find and check them again.
    /// A unit with a path in <paramref name="keepUnchecked"/> keeps the user's own choice.
    /// </summary>
    private void SelectCleanResetUnits(
        FileOrganizationPlan plan,
        IReadOnlySet<string> resetPaths,
        IReadOnlySet<string>? keepUnchecked)
    {
        var safe = GetSafeInitialSelectionPaths(plan);
        var rows = MatchedFiles
            .Where(row => resetPaths.Contains(row.FilePath) && row.IsReadyPreview)
            .ToList();
        var blockedUnits = rows
            .Where(row => !safe.Contains(row.FilePath) || keepUnchecked?.Contains(row.FilePath) == true)
            .Select(ReviewUnitKey)
            .ToHashSet(StringComparer.Ordinal);
        var selected = rows.Where(row => !blockedUnits.Contains(ReviewUnitKey(row))).ToArray();
        if (selected.Length == 0)
            return;
        SetReviewSelection(selected, selected: true);
        NotifyReviewSelectionChanged();
    }

    private static string ReviewUnitKey(FileItemViewModel row) =>
        row.UnitId == Guid.Empty ? row.FilePath : row.UnitId.ToString("D");

    [RelayCommand(CanExecute = nameof(CanEditInput))]
    private void ClearMatches()
    {
        if (!CanEditInput) return;
        using var transition = new Transition(this);
        RevokePreview();
        _discardPendingRows = true;
        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
        // Completed rows can survive the clear; the discarded plan's filter must not.
        SetReviewRowFilter(ReviewRowFilter.All);
        StatusMessage = HasCompletedBatch
            ? UiText.Get("HomePendingCleared")
            : UiText.Get("HomeMatchesCleared");
    }

    private void FlushDiscardedRows()
    {
        if (!_discardPendingRows) return;
        _discardPendingRows = false;
        if (MatchedFiles.Count == 0) return;
        if (!HasCompletedBatch)
            MatchedFiles.Clear();
        else
            foreach (var row in MatchedFiles.Where(row => row.IsPendingPreview).ToList())
                MatchedFiles.Remove(row);
    }

    [RelayCommand]
    private void PasteFiles()
    {
        // Placeholder for clipboard paste — will be wired in Phase 2
        _notificationService?.ShowInfo(UiText.Get("HomeClipboardComingSoon"));
    }

    /// <summary>
    /// Adds files to the original files pane programmatically (for drag-and-drop).
    /// Handles both files and folders — folders are scanned recursively.
    /// </summary>
    public void AddFiles(IEnumerable<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        if (_handoff is { Preparing: true } pending)
        {
            AddFilesCore(filePaths, pending.Additions);
            return;
        }
        if (!CanEditInput) return;
        using var transition = new Transition(this);
        var interruptedMatch = _operation?.Kind is Work.Preview or Work.Episodes;
        RevokePreview();
        InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
        AddFilesCore(filePaths);
        UpdateStatusMessage();
        if (interruptedMatch && _operation is null)
            StatusMessage = UiText.Format("HomeFilesChanged", StatusMessage);
    }

    private void AddFilesCore(IEnumerable<string> filePaths, ICollection<FileItemViewModel>? prepared = null)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var existingPaths = OriginalFiles
            .Select(file => file.FilePath)
            .ToHashSet(comparer);
        // Check a fresh batch by default, but don't widen an existing selection.
        if (prepared is null && !OriginalFiles.Any(row => row.IsSelected))
            _sourceSelectionEdited = false;
        foreach (var path in filePaths)
        {
            // If path is a directory, queue a scan
            if (prepared is null && Directory.Exists(path))
            {
                // AddFiles already owns the input transition.
                if (CanEditInput || _operation?.Kind == Work.Drop)
                    _ = QueueDropAsync(new[] { path });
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
                MatchConfidence = 0,
                IsSelected = prepared is null && !_sourceSelectionEdited
            };
            if (_operation?.Kind == Work.Drop && _review is not null)
            {
                _discardPendingRows = true;
                InvalidateApprovedPlan(preserveCompletedApplication: HasCompletedBatch);
            }
            (prepared ?? OriginalFiles).Add(item);
        }
    }

    /// <summary>
    /// Adds a batch of dropped files and folders through the production discovery pipeline.
    /// </summary>
    /// <returns>Whether any files were added.</returns>
    public Task<bool> AddDroppedPathsAsync(IEnumerable<string> paths)
    {
        if (CanAcceptDrop) return QueueDropAsync(paths);
        ReportDropRefused();
        return Task.FromResult(false);
    }

    internal Task<bool> AddExplorerSelectionAsync(string[] paths)
    {
        if (paths.Length == 0 || paths.Any(path =>
                !Path.IsPathFullyQualified(path) || path.IndexOfAny(['\0', '\r', '\n', '"']) >= 0))
        {
            StatusMessage = UiText.Get("HomeInvalidExplorerPaths");
            _notificationService?.ShowWarning(StatusMessage);
            return Task.FromResult(false);
        }

        if (CanAcceptDrop) return QueueDropAsync(paths, fromExplorer: true);
        _notificationService?.ShowWarning(UiText.Get("HomeExplorerBusy"));
        return Task.FromResult(false);
    }

    internal void ReportDropRefused() =>
        _notificationService?.ShowWarning(
            UiText.Get("HomeDropRefused"));

    private async Task<bool> QueueDropAsync(IEnumerable<string> paths, bool fromExplorer = false)
    {
        var gateAcquired = false;
        var terminalStatus = string.Empty;
        if (Interlocked.Increment(ref _pendingDropBatches) == 1)
        {
            BeginOperation(Work.Drop);
            IsScanning = true;
            StatusMessage = fromExplorer ? UiText.Get("HomeAddingExplorer") : UiText.Get("HomeAddingDrop");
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
                terminalStatus = UiText.Get("HomeDropEmpty");
                return false;
            }

            _sourceFolders.UnionWith(scanRoots.Where(Directory.Exists));
            var selectedFolder = scanRoots.FirstOrDefault(Directory.Exists);
            if (selectedFolder is not null)
            {
                SelectedFolder = selectedFolder;
                StatusMessage = UiText.Format("HomeScanning", Path.GetFileName(selectedFolder));
            }
            else if (!fromExplorer)
            {
                StatusMessage = UiText.Get("HomeAddingFiles");
            }

            var beforeCount = OriginalFiles.Count;
            var discoveredPaths = await Task.Run(() =>
                _mediaFileDiscovery.ScanMany(
                    scanRoots,
                    recursive: true,
                    path => ProductionWorkflowSettings.CreateFilterOptions(
                        File.Exists(path) ? Path.GetDirectoryName(path)! : path,
                        preset,
                        includeSubtitles: true,
                        includeSidecars: false)).ToArray());
            using (new Transition(this))
                AddFilesCore(discoveredPaths);

            if (OriginalFiles.Count > beforeCount)
            {
                _autoMatchAfterDropBatch |= !fromExplorer && OriginalFiles.Skip(beforeCount).Any(row => row.IsSelected);
            }
            else
            {
                terminalStatus = fromExplorer
                    ? UiText.Get("HomeExplorerNoMedia")
                    : UiText.Get("HomeDropNoMedia");
                _notificationService?.ShowWarning(terminalStatus);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            if (fromExplorer)
            {
                _logger.LogError(ex, "Failed to add the File Explorer selection");
                terminalStatus = UiText.Get("HomeExplorerAddFailed");
                _notificationService?.ShowError(terminalStatus);
            }
            else
            {
                ReportDroppedItemsError(ex);
                terminalStatus = UiText.Get("HomeDropAddFailed");
            }
            return false;
        }
        finally
        {
            if (gateAcquired)
                _dropBatchGate.Release();

            // Only the last queued drop releases the shared owner. Capture it before
            // the terminal status can synchronously start another drop group.
            var operation = _operation;
            if (Interlocked.Decrement(ref _pendingDropBatches) == 0 && operation is { Kind: Work.Drop })
            {
                var autoMatch = _autoMatchAfterDropBatch;
                _autoMatchAfterDropBatch = false;
                using (operation)
                {
                    if (string.IsNullOrEmpty(terminalStatus))
                        UpdateStatusMessage();
                    else
                        StatusMessage = terminalStatus;
                    if (operation.IsCurrent)
                        IsScanning = false;
                }
                if (autoMatch && AutoMatchOnDrop && CanMatchFiles && CanStart)
                    await MatchAsync();
            }
        }
    }

    /// <summary>Reports a native storage-item or discovery failure for a dropped batch.</summary>
    public void ReportDroppedItemsError(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        _logger.LogError(ex, "Failed to add dropped files and folders");
        _notificationService?.ShowError(
            UiText.Get("HomeDropFailed"));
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
        _sourceFolders.Add(Path.GetFullPath(folderPath));
        var options = ProductionWorkflowSettings.CreateFilterOptions(
            folderPath,
            SelectedPreset,
            includeSubtitles: true,
            includeSidecars: false);

        var paths = await Task.Run(() => _mediaFileDiscovery.Scan(folderPath, recursive: true, options).ToArray());
        AddFilesCore(paths);
        UpdateStatusMessage();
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

    /// <summary>The answer to whether a file name may be sent to an AI service.</summary>
    internal readonly record struct SuggestionConsent(bool Send, bool Remember);

    /// <summary>The answer to whether files may leave the list, and whether to stop asking this session.</summary>
    internal readonly record struct RemoveFromListAnswer(bool Remove, bool DontAskAgain);

    private sealed record PreviewConfiguration(
        IReadOnlyDictionary<string, string> Patterns, RenameDestinations Destinations,
        bool IncludeCompanions, bool RemoveEmptyFolders)
    {
        public string OutputRoot => Destinations.OutputRoot;

        // Files that joined the review after its plan was made keep their own destination.
        private IReadOnlyDictionary<string, PreviewConfiguration> Added { get; init; } =
            new Dictionary<string, PreviewConfiguration>();

        public string RootFor(string path) => Added.TryGetValue(path, out var own)
            ? own.OutputRoot
            : Destinations.RootFor(path);

        public FileOrganizationResult ResolveDestination(FileOrganizationResult preview)
        {
            if (!Added.TryGetValue(preview.OriginalPath, out var own))
                return Destinations.Resolve(preview);
            var resolved = own.ResolveDestination(preview);
            var root = resolved.OutputRoot ?? own.OutputRoot;
            return resolved with { OutputRoot = root == OutputRoot ? null : root };
        }

        public PreviewConfiguration With(string path, PreviewConfiguration own)
        {
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            return this with
            {
                Patterns = new Dictionary<string, string>(Patterns, comparer) { [path] = own.Patterns[path] },
                Added = new Dictionary<string, PreviewConfiguration>(Added, comparer) { [path] = own }
            };
        }
    }

    private static string SourceFolder(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new InvalidOperationException(UiText.Format("HomeCannotDetermineFolder", path)).Localized();

    private async Task<PreviewConfiguration> GetPreviewConfigurationAsync(
        IReadOnlyList<string> filePaths,
        PresetDefinitionSettings? preset,
        CancellationToken ct,
        MediaType? mediaType = null)
    {
        var settings = _settingsRepository is null
            ? new AppSettings()
            : await _settingsRepository.LoadAsync();
        ct.ThrowIfCancellationRequested();
        SetSuggestionServiceReady(settings);
        var plan = _workflowSettings.Plan(settings, filePaths, new(preset, mediaType));
        var patterns = plan.Targets.ToDictionary(
            pair => pair.Key, pair => pair.Value.Pattern,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return new PreviewConfiguration(
            patterns,
            plan.CreateDestinations(),
            settings.RenameCompanionFiles,
            settings.RemoveEmptySourceFolders);
    }
    private void UpdateStatusMessage()
    {
        if (OriginalFiles.Count == 0)
        {
            StatusMessage = UiText.Get("HomeNoFiles");
        }
        else
        {
            StatusMessage = UiText.Format("HomeFilesLoaded", OriginalFiles.Count);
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

    private async Task<HistorySessionViewModel?> GetUndoSessionAsync(Guid sessionId) =>
        _undoService is null
            ? null
            : ToUndoSession(await _undoService.GetJournalAsync(), sessionId);

    private static HistorySessionViewModel? ToUndoSession(IEnumerable<UndoEntry> journal, Guid sessionId)
    {
        var entries = journal
            .Where(entry =>
                entry.SessionId == sessionId &&
                entry.State is UndoEntryState.Committed or UndoEntryState.RollbackFailed)
            .ToList();

        if (entries.Count == 0)
            return null;
        var session = new HistorySessionViewModel(entries);
        return session.RevertibleEntryCount == session.FileCount ? session : null;
    }

    /// <summary>
    /// Applies reverts recorded outside this page, such as History's session or checked-file
    /// revert, to the completed batch so reverted rows lose their applied state and Undo only
    /// offers what the journal can still revert.
    /// </summary>
    public async Task ReconcileCompletedBatchAsync()
    {
        if (_undoService is null || _completedBatchId is not { } batchId || !CanStart)
            return;

        IReadOnlyList<UndoEntry> journal;
        try
        {
            journal = await _undoService.GetJournalAsync(includeUndone: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reconcile completed batch {BatchId} with history", batchId);
            if (_completedBatchId == batchId)
                CanUndo = false;
            return;
        }

        if (!CanStart || _completedBatchId != batchId)
            return;

        var reverted = 0;
        foreach (var entry in journal.Where(entry =>
            entry.SessionId == batchId && entry.State == UndoEntryState.Undone))
        {
            if (!MatchedFiles.Any(row => IsCompletedRowFor(row, entry.OriginalPath, entry.NewPath)))
                continue;
            RestoreCompletedRows(entry.OriginalPath, entry.NewPath);
            reverted++;
        }

        CanUndo = _completedBatchId is { } remaining && ToUndoSession(journal, remaining) is not null;
        if (reverted == 0)
            return;

        PreserveSourceSelectionIntent();
        StatusMessage = UiText.Format("ReviewUndoSummary", reverted == 1
            ? UiText.Format("ReviewRevertedOne", reverted)
            : UiText.Format("ReviewRevertedMany", reverted));
    }

    private static bool IsCompletedRowFor(FileItemViewModel row, string originalPath, string newPath) =>
        row.IsCompleted &&
        (string.Equals(row.FilePath, originalPath, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(row.AppliedPath, newPath, StringComparison.OrdinalIgnoreCase));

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
        foreach (var row in MatchedFiles.Where(row => IsCompletedRowFor(row, originalPath, newPath)))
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
            Header = UiText.Get("HomeNewFilename"),
            PlaceholderText = UiText.Get("HomeNewFilenamePlaceholder"),
            SelectionStart = 0,
            SelectionLength = Path.GetFileNameWithoutExtension(
                row.PreviewDestinationFileName).Length
        };
        AutomationProperties.SetName(textBox, UiText.Get("HomeNewFilenameName"));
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
        string? suggestion = null;
        var suggest = new Button
        {
            Content = new TextBlock
            {
                Text = UiText.Get("HomeSuggestFilename"),
                TextWrapping = TextWrapping.Wrap
            },
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(suggest, UiText.Get("HomeSuggestFilename"));
        AutomationProperties.SetHelpText(suggest, UiText.Get("HomeSuggestFilenameHint"));
        AutomationProperties.SetAutomationId(suggest, "SuggestAvailableNameButton");
        ToolTipService.SetToolTip(suggest, UiText.Get("HomeSuggestFilenameHint"));
        suggest.Click += (_, _) =>
        {
            if (suggestion is not { } name)
                return;
            textBox.Text = name;
            textBox.Select(0, Path.GetFileNameWithoutExtension(name).Length);
            textBox.Focus(FocusState.Programmatic);
        };
        content.Children.Add(textBox);
        content.Children.Add(validation);
        content.Children.Add(suggest);
        var dialog = new ContentDialog
        {
            Title = UiText.Get("HomeEditDestinationTitle"),
            Content = content,
            PrimaryButtonText = UiText.Get("HomeUpdate"),
            CloseButtonText = UiText.Get("HomeCancel"),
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
            var (message, available) = await Task.Run(
                () => (GetDestinationFileNameValidationError(row, text),
                    SuggestAvailableDestinationFileName(row, text)),
                current.Token);
            if (current.IsCancellationRequested)
                return;

            suggestion = available;
            suggest.Visibility = available is null ? Visibility.Collapsed : Visibility.Visible;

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
            Title = UiText.Get("HomeRevertBatch"),
            Content = new RevertConfirmation(
                session.FileCount == 1
                    ? UiText.Format("HomeRevertOnePrompt", session.FormattedTimestamp)
                    : UiText.Format("HomeRevertManyPrompt", session.FileCount, session.FormattedTimestamp),
                session.DisplayEntries),
            PrimaryButtonText = UiText.Get("HomeRevertBatch"),
            CloseButtonText = UiText.Get("HomeCancel"),
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmReplaceAsync(int count)
    {
        var dialog = new ContentDialog
        {
            Title = UiText.Get("HomeReplaceTitle"),
            Content = UiText.Format("HomeReplacePrompt", count == 1
                ? UiText.Get("HomeDisplaceOne")
                : UiText.Format("HomeDisplaceMany", count)),
            PrimaryButtonText = UiText.Get("HomeReplaceReviewed"),
            CloseButtonText = UiText.Get("HomeCancel"),
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<SuggestionConsent> AskToSendFileNameAsync(string fileName, LlmDestination destination)
    {
        var remember = new CheckBox
        {
            Content = new TextBlock
            {
                Text = UiText.Format("SuggestConsentRemember", destination.ServiceName),
                TextWrapping = TextWrapping.Wrap
            }
        };
        AutomationProperties.SetName(remember, UiText.Format("SuggestConsentRemember", destination.ServiceName));
        AutomationProperties.SetAutomationId(remember, "SuggestConsentRemember");
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Format("SuggestConsentPrompt", destination.ServiceName, destination.Host),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = fileName,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = UiText.Format("SuggestConsentDetails", destination.ServiceName),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(remember);
        var dialog = new ContentDialog
        {
            Title = UiText.Format("SuggestConsentTitle", destination.ServiceName),
            Content = new ScrollViewer { Content = content },
            PrimaryButtonText = UiText.Get("SuggestConsentSend"),
            CloseButtonText = UiText.Get("HomeCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(dialog, "SuggestConsentDialog");
        var isAllowed = await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
        return new SuggestionConsent(isAllowed, isAllowed && remember.IsChecked == true);
    }

    private async Task<RemoveFromListAnswer> AskToRemoveFromListAsync(int pending, bool clearList)
    {
        var dontAsk = new CheckBox
        {
            Content = new TextBlock
            {
                Text = UiText.Get("HomeRemoveFromListDontAsk"),
                TextWrapping = TextWrapping.Wrap
            }
        };
        AutomationProperties.SetName(dontAsk, UiText.Get("HomeRemoveFromListDontAsk"));
        AutomationProperties.SetAutomationId(dontAsk, "RemoveFromListDontAskAgain");
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Format("HomeRemoveFromListPrompt", pending),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(dontAsk);
        var dialog = new ContentDialog
        {
            Title = UiText.Get(clearList ? "HomeClearListTitle" : "HomeRemoveCheckedTitle"),
            Content = new ScrollViewer { Content = content },
            PrimaryButtonText = UiText.Get(clearList ? "HomeClearListConfirm" : "HomeRemoveCheckedConfirm"),
            CloseButtonText = UiText.Get("HomeCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(dialog, "RemoveFromListDialog");
        var remove = await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
        return new RemoveFromListAnswer(remove, remove && dontAsk.IsChecked == true);
    }
#endif

    /// <summary>
    /// Shows the native match chooser, including manual title search outside provider-ID recovery.
    /// </summary>
    private async Task<ReviewedMatchSelection?> ShowReviewedMatchSelectionDialogAsync(
        string filePath,
        string displayName,
        IEnumerable<MatchSuggestion> suggestions,
        MediaType mediaType,
        bool providerIdOnly = false,
        string? suggestedBy = null)
    {
        var vm = new MatchSelectionViewModel();
        vm.LoadSuggestions(
            displayName,
            suggestions,
            mediaType,
            GetExactIdProviderNames(),
            providerIdOnly,
            suggestedBy);
        if (!providerIdOnly &&
            _matchingPipeline is IManualMatchSearchPipeline manualSearch)
        {
            vm.ConfigureManualSearch(
                (_, query, cancellationToken) =>
                    manualSearch.SearchByTitleAsync(filePath, query, cancellationToken),
                exception => _logger.LogWarning(
                    exception,
                    "Manual title search failed for {FilePath}",
                    filePath));
        }

        try
        {
            if (MatchDialogPresenter is not null)
            {
                return await MatchDialogPresenter(vm) is { } presented
                    ? new ReviewedMatchSelection(presented, vm.ApplySeriesChoice)
                    : null;
            }
#if MEDIAMATH_TESTS
            return null;
#else
            var dialog = new MatchSelectionDialog(vm);

            var result = await GetDialogService().ShowAsync(dialog);
            return (result == ContentDialogResult.Primary || dialog.WasConfirmedFromList) &&
                   vm.SelectedSelection is { } selection
                ? new ReviewedMatchSelection(selection, vm.ApplySeriesChoice)
                : null;
#endif
        }
        finally
        {
            vm.CancelManualSearch();
        }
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

    private static Task<SuggestionConsent> AskToSendFileNameAsync(string fileName, LlmDestination destination) =>
        Task.FromResult(default(SuggestionConsent));

    // Tests without a prompt hook act as a person who confirms.
    private static Task<RemoveFromListAnswer> AskToRemoveFromListAsync(int pending, bool clearList) =>
        Task.FromResult(new RemoveFromListAnswer(Remove: true, DontAskAgain: false));
#endif

    // ── Preset support ──────────────────────────────────────────────

    private static readonly string[] MatchModeValues = ["opportunistic", "strict"];
    private static readonly RenameAction[] RenameActionValues =
        [RenameAction.Move, RenameAction.Copy, RenameAction.Hardlink, RenameAction.Symlink,
            RenameAction.Reflink, RenameAction.Clone, RenameAction.Test];

    private RenameAction GetSelectedRenameAction() =>
        RenameActionValues[Math.Clamp(SelectedRenameActionIndex, 0, RenameActionValues.Length - 1)];

    private void PreserveSourceSelectionIntent() =>
        NotifyReviewStateChanged();

    private void NotifyReviewSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedReviewedFileCount));
        OnPropertyChanged(nameof(AreAllReviewedFilesSelected));
        OnPropertyChanged(nameof(AreAllRowsIncluded));
        OnPropertyChanged(nameof(ApplyButtonLabel));
        NotifyApplyScopeChanged();
    }

    private void InvalidateApprovedPlan(
        bool preserveCompletedApplication = false,
        RenameAction? failedAction = null)
    {
        var stateChanged =
            _review is not null ||
            _hasCompletedApplication != preserveCompletedApplication ||
            _failedAction != failedAction;
        _review = null;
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

    private void NotifyInputAvailabilityChanged()
    {
        NotifyReviewStateChanged();
        OnPropertyChanged(nameof(CanEditInput));
        OnPropertyChanged(nameof(CanRemoveFiles));
        OnPropertyChanged(nameof(CanRemoveCheckedFiles));
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        RemoveCheckedFilesCommand.NotifyCanExecuteChanged();
        ClearFilesCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        ClearMatchesCommand.NotifyCanExecuteChanged();
        SortOriginalFilesCommand.NotifyCanExecuteChanged();
        SortMatchedFilesCommand.NotifyCanExecuteChanged();
        SelectRenameActionCommand.NotifyCanExecuteChanged();
        MatchWithDatasourceCommand.NotifyCanExecuteChanged();
#if !MEDIAMATH_TESTS
        AddFilesCommand.NotifyCanExecuteChanged();
        AddFolderCommand.NotifyCanExecuteChanged();
#endif
    }

    private void NotifyWorkflowGuidanceChanged()
    {
        OnPropertyChanged(nameof(WorkflowStepTitle));
        OnPropertyChanged(nameof(CompactWorkflowTitle));
        OnPropertyChanged(nameof(WorkflowGuidance));
        OnPropertyChanged(nameof(ApplyButtonToolTip));
        OnPropertyChanged(nameof(WorkflowSeverity));
    }

    private void NotifyReviewStateChanged()
    {
        SyncAlignment();
        SyncVisiblePairedReviewRows();
        NotifyApplyScopeChanged();
        OnPropertyChanged(nameof(HasDestinationConflicts));
        var canSelectReview = HasSelectableReviewedFiles;
        foreach (var pair in PairedReviewRows)
            pair.SetSelectionAvailability(HasSelectableOriginalFiles, canSelectReview);
        OnPropertyChanged(nameof(HasSelectableOriginalFiles));
        SelectAllCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectableReviewedFiles));
        OnPropertyChanged(nameof(HasReviewRows));
        OnPropertyChanged(nameof(HasSelectableInclusionRows));
        OnPropertyChanged(nameof(AreAllRowsIncluded));
        OnPropertyChanged(nameof(PrimaryAction));
        OnPropertyChanged(nameof(ApplyButtonLabel));
        SelectAllReviewedCommand.NotifyCanExecuteChanged();
        RemoveCheckedFilesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyRenames));
        OnPropertyChanged(nameof(CanMatchFiles));
        NotifyWorkflowGuidanceChanged();
        MatchCommand.NotifyCanExecuteChanged();
        ChooseMatchCommand.NotifyCanExecuteChanged();
        MatchByProviderIdCommand.NotifyCanExecuteChanged();
        SuggestMatchCommand.NotifyCanExecuteChanged();
        EditDestinationFileNameCommand.NotifyCanExecuteChanged();
        ChooseDestinationFolderCommand.NotifyCanExecuteChanged();
        SkipReviewedUnitCommand.NotifyCanExecuteChanged();
        EditMatchCommand.NotifyCanExecuteChanged();
        EditReviewDestinationCommand.NotifyCanExecuteChanged();
        RematchRowCommand.NotifyCanExecuteChanged();
        MoveReviewRowUpCommand.NotifyCanExecuteChanged();
        MoveReviewRowDownCommand.NotifyCanExecuteChanged();
        RevealReviewRowCommand.NotifyCanExecuteChanged();
        AutoNumberReviewedUnitCommand.NotifyCanExecuteChanged();
        ReplaceReviewedUnitCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        ApplyRenamesCommand.NotifyCanExecuteChanged();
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

    /// <summary>Changes the preset and its input together, or refuses before publishing either.</summary>
    internal bool TrySelectPreset(PresetDefinitionSettings? value)
    {
        // Like source edits, a preset edit can cancel even a publishing preview.
        // Do not nest it inside a different input change or an exclusive owner.
        if (!CanEditInput || (_transitionDepth != 0 && _operation is null)) return false;
        // Explicitly picking the active preset reapplies any overridden settings.
        if (_selectedPreset is null && value is null) return true;

        using var transition = new Transition(this);
        _inputVersion++;
        var revoked = RevokePreview();
        OnPropertyChanging(nameof(SelectedPreset));
        _selectedPreset = value;
        _notificationService?.Clear();
        InvalidateApprovedPlan();
        if (!_discardPendingRows)
            MatchedFiles.Clear();
        if (revoked)
            StatusMessage = UiText.Get("HomePresetChanged");
        PresetDatasourceWarning = string.Empty;
        if (value is null)
        {
            ActiveDatasource = "auto";
            ActiveDatasourceLabel = UiText.Get("HomeAuto");
            ActiveMatchMode = "smart";
            SelectedModeIndex = 0;
            SelectedRenameActionIndex = 0;
        }
        else
        {
            ApplyPresetSettings(value);
        }

        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(HasActivePreset));
        OnPropertyChanged(nameof(PresetsButtonText));
        return true;
    }

    /// <summary>Maps a preset definition to the current session options.</summary>
    public void ApplyPreset(PresetDefinitionSettings preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        TrySelectPreset(preset);
    }

    private void ApplyPresetSettings(PresetDefinitionSettings preset)
    {
        _logger.LogInformation("Applying preset '{Name}'", preset.Name);

        var originalDatasource = preset.Datasource;
        var normalizedDatasource = NormalizeDatasource(originalDatasource);
        if (!IsSupportedDatasource(originalDatasource))
        {
            PresetDatasourceWarning =
                UiText.Format("HomePresetDatasourceGone", originalDatasource);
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
            AddFilesCore(_mediaFileDiscovery.Scan(
                preset.InputFolder,
                recursive: true,
                options));
            UpdateStatusMessage();
        }

        if (!string.IsNullOrEmpty(PresetDatasourceWarning))
            _notificationService?.ShowWarning(PresetDatasourceWarning);
        else
            _notificationService?.ShowInfo(UiText.Format("HomePresetApplied", preset.Name));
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
                    _notificationService?.ShowSuccess(UiText.Get("HomePresetSaved"));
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
            _notificationService?.ShowError(UiText.Format("HomePresetsError", FailureText.Describe(ex)));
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
            return UiText.Get("HomeAuto");

        var registered = _datasourceCatalog.FindProvider(datasource);
        if (registered is not null)
            return PresetEditorViewModel.DatasourceLabel(FileItemViewModel.NormalizeProviderDisplayName(registered.DisplayName));

        var fallback = _datasourceCatalog.Get(datasource);
        if (fallback.SelectionValue == "auto")
            return FileItemViewModel.NormalizeProviderDisplayName(datasource);

        var suffix = fallback.Label.IndexOf(" (", StringComparison.Ordinal);
        return PresetEditorViewModel.DatasourceLabel(FileItemViewModel.NormalizeProviderDisplayName(
            suffix < 0 ? fallback.Label : fallback.Label[..suffix]));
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

    private Task EnqueueAndWaitAsync(Action action)
    {
#if MEDIAMATH_TESTS
        // Like DispatcherQueue, never run UI work on the worker that finished the read.
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        PostToTestUi(() =>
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
        });
        return completion.Task;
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
                new InvalidOperationException(UiText.Get("HomeEnqueueFailed")));
        }

        return completion.Task;
#endif
    }

#if MEDIAMATH_TESTS
    private void PostToTestUi(Action action)
    {
        lock (_conflictComparisonTaskGate)
        {
            _testUiWork.Enqueue(action);
            _testUiWorkQueued.TrySetResult();
        }
    }
#endif

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
