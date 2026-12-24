using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
#if !MEDIAMATH_TESTS
using Microsoft.UI.Xaml.Automation;
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the History page — shows rename operation history grouped into sessions,
/// with revert, export, and clear capabilities.
/// </summary>
public partial class HistoryViewModel : ViewModelBase
{
    private readonly IUndoService _undoService;
    private readonly IRenameHistoryService _history;
    private readonly IRenameAuditLog? _auditLog;
    private readonly ILogger<HistoryViewModel> _logger;
    private readonly Func<Task<bool>> _confirmClearHistory;
    private readonly Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>
        _confirmRevertSession;
    private readonly Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>
        _confirmRevertCheckedFiles;
    private readonly Func<HistoryEntryViewModel, Task<bool>> _revealEntry;
    private HistorySessionViewModel? _observedSelectionSession;
    private HistoryRevertScope? _revertingScope;
    private string? _sessionStatus;
#if !MEDIAMATH_TESTS
    private readonly IDialogService? _dialogService;
#endif

    /// <summary>Gets the collection of history sessions.</summary>
    public ObservableCollection<HistorySessionViewModel> Sessions { get; } = [];

    /// <summary>Gets the sessions that match the current search.</summary>
    public ObservableCollection<HistorySessionViewModel> FilteredSessions { get; } = [];

    /// <summary>Gets the per-entry outcomes from the latest selected-session revert.</summary>
    public ObservableCollection<string> LastUndoResults { get; } = [];

    /// <summary>Occurs after a selected-session revert attempt finishes.</summary>
    public event EventHandler? RevertCompleted;

    // Individual journal calls are locked, but confirmation, undo, refresh and publication
    // must also exclude each other across both revert commands and Clear.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClearHistory), nameof(CanRevertSelected), nameof(CanRevertCheckedFiles))]
    [NotifyCanExecuteChangedFor(nameof(ClearHistoryCommand), nameof(RevertSelectedCommand), nameof(RevertCheckedFilesCommand))]
    private partial bool IsChangingHistory { get; set; }

    /// <summary>Gets or sets the text used to filter history sessions.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets or sets the currently selected history session.</summary>
    [ObservableProperty]
    public partial HistorySessionViewModel? SelectedSession { get; set; }

    /// <summary>Gets or sets a value indicating whether the history is empty.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether any history entries exist.</summary>
    [ObservableProperty]
    public partial bool HasHistory { get; set; }

    /// <summary>Gets a value indicating whether the last revert produced diagnostics.</summary>
    public bool HasUndoResults => LastUndoResults.Count > 0;

    /// <summary>Gets the summary for the last revert.</summary>
    [ObservableProperty]
    public partial string LastUndoSummary { get; set; } = string.Empty;

    /// <summary>Gets or sets whether the latest revert result is visible.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRevertDetails))]
    public partial bool IsRevertResultOpen { get; set; }

    /// <summary>Gets whether to show separate file outcomes instead of a single inline result.</summary>
    public bool ShowRevertDetails => IsRevertResultOpen && LastUndoResults.Count > 1;

    /// <summary>Gets or sets the semantic severity of the latest revert result.</summary>
    [ObservableProperty]
    public partial InfoBarSeverity RevertResultSeverity { get; set; } = InfoBarSeverity.Informational;

    /// <summary>Gets or sets the heading for the latest revert result.</summary>
    [ObservableProperty]
    public partial string RevertResultTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the message announced by the revert InfoBar.</summary>
    [ObservableProperty]
    public partial string RevertResultMessage { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether the last revert attempt succeeded.</summary>
    internal bool LastRevertSucceeded { get; private set; }

    /// <summary>Gets a value indicating whether the current search has no matches.</summary>
    public bool HasNoSearchResults => HasHistory && FilteredSessions.Count == 0;

    /// <summary>Gets a value indicating whether history can be cleared.</summary>
    public bool CanClearHistory => HasHistory && !IsChangingHistory;

    /// <summary>Gets a value indicating whether history can be exported.</summary>
    public bool CanExportHistory => HasHistory;

    private bool HasRevertibleSelection =>
        SelectedSession?.HasStableIdentities == true &&
        SelectedSession.RevertibleEntryCount > 0;

    // Keep the invoking button focusable while the dialog closes. The command itself
    // remains guarded; disabling the invoker would automatically move focus to Export.
    public bool CanRevertSelected =>
        (!IsChangingHistory || _revertingScope == HistoryRevertScope.Session) && HasRevertibleSelection;

    /// <summary>Gets a value indicating whether checked files can be reverted.</summary>
    public bool CanRevertCheckedFiles =>
        (!IsChangingHistory || _revertingScope == HistoryRevertScope.CheckedFiles) &&
        HasRevertibleSelection &&
        SelectedSession!.CheckedEntries.Count > 0;

    private bool CanStartSessionRevert => !IsChangingHistory && CanRevertSelected;
    private bool CanStartCheckedRevert => !IsChangingHistory && CanRevertCheckedFiles;

    /// <summary>Gets the number of checked files in the selected session.</summary>
    public int CheckedEntryCount => SelectedSession?.CheckedEntries.Count ?? 0;

    /// <summary>Gets the scoped revert action label.</summary>
    public string RevertCheckedFilesLabel =>
        UiText.Format("ReviewRevertChecked", CheckedEntryCount);

    /// <summary>Gets the selected-session checkbox count.</summary>
    public string CheckedSelectionSummary =>
        UiText.Format("ReviewCheckedCount", CheckedEntryCount, SelectedSession?.RevertibleEntryCount ?? 0);

    /// <summary>Gets a value indicating whether the selection is a legacy, identity-less session.</summary>
    public bool HasLegacySelection =>
        SelectedSession is not null && !SelectedSession.HasStableIdentities;

    /// <summary>Gets plain-language guidance for entries without safe stable identities.</summary>
    public string LegacySelectionMessage => UiText.Get("ReviewHistoryMissingIdentities");

    /// <summary>Gets or sets the status message displayed on the History page.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = UiText.Get("ReviewHistoryLoading");

    // WinUI announces the result InfoBar. Don't interrupt it with refreshed counts.
    internal bool IsReverting => _revertingScope is not null;
    internal string StatusAnnouncement => IsReverting ? string.Empty : StatusMessage;

    /// <summary>Gets the display entries for the currently selected session.</summary>
    public IReadOnlyList<HistoryEntryViewModel> SelectedSessionEntries =>
        SelectedSession?.DisplayEntries ?? Array.Empty<HistoryEntryViewModel>();

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryViewModel"/> class.
    /// </summary>
    /// <param name="undoService">The undo service used to load and revert history.</param>
    /// <param name="confirmClearHistory">Optional clear-history confirmation used by tests.</param>
    public HistoryViewModel(
        IUndoService undoService,
        Func<Task<bool>>? confirmClearHistory = null,
        Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>?
            confirmRevertSession = null,
        Func<HistoryEntryViewModel, Task<bool>>? revealEntry = null,
        Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>?
            confirmRevertCheckedFiles = null,
        ILogger<HistoryViewModel>? logger = null,
        IRenameHistoryService? history = null,
        IRenameAuditLog? auditLog = null
#if !MEDIAMATH_TESTS
        , IDialogService? dialogService = null
#endif
    )
    {
        ArgumentNullException.ThrowIfNull(undoService);
        _undoService = undoService;
        _history = history ?? new RenameHistoryService(undoService);
        _auditLog = auditLog;
        _logger = logger ?? NullLogger<HistoryViewModel>.Instance;
#if !MEDIAMATH_TESTS
        _dialogService = dialogService;
#endif
        _confirmClearHistory = confirmClearHistory ?? ConfirmClearHistoryAsync;
        _confirmRevertSession = confirmRevertSession ?? ConfirmRevertSessionAsync;
        _revealEntry = revealEntry ?? RevealEntryAsync;
        _confirmRevertCheckedFiles =
            confirmRevertCheckedFiles ?? ConfirmRevertCheckedFilesAsync;
        LastUndoResults.CollectionChanged += (_, _) =>
            OnPropertyChanged(nameof(HasUndoResults));
    }

    partial void OnIsEmptyChanged(bool value)
    {
        HasHistory = !value;
        OnPropertyChanged(nameof(CanClearHistory));
        OnPropertyChanged(nameof(CanExportHistory));
        ClearHistoryCommand.NotifyCanExecuteChanged();
#if !MEDIAMATH_TESTS
        ExportCommand.NotifyCanExecuteChanged();
#endif
    }

    partial void OnSearchTextChanged(string value)
    {
        ClearRevertResult();
        RefreshFilteredSessions();
    }

    partial void OnSelectedSessionChanged(HistorySessionViewModel? value)
    {
        ClearRevertResult();
        if (!IsChangingHistory && StatusMessage == _sessionStatus)
            ShowSessionStatus();

        if (_observedSelectionSession is not null)
        {
            foreach (var entry in _observedSelectionSession.DisplayEntries)
                entry.PropertyChanged -= OnEntrySelectionChanged;
        }

        _observedSelectionSession = value;
        if (value is not null)
        {
            foreach (var entry in value.DisplayEntries)
                entry.PropertyChanged += OnEntrySelectionChanged;
        }

        OnPropertyChanged(nameof(SelectedSessionEntries));
        NotifyRevertSelectionChanged();
    }

    private void OnEntrySelectionChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(HistoryEntryViewModel.IsChecked))
            NotifyRevertSelectionChanged();
    }

    private void NotifyRevertSelectionChanged()
    {
        OnPropertyChanged(nameof(CanRevertSelected));
        OnPropertyChanged(nameof(CanRevertCheckedFiles));
        OnPropertyChanged(nameof(CheckedEntryCount));
        OnPropertyChanged(nameof(RevertCheckedFilesLabel));
        OnPropertyChanged(nameof(CheckedSelectionSummary));
        OnPropertyChanged(nameof(HasLegacySelection));
        RevertSelectedCommand.NotifyCanExecuteChanged();
        RevertCheckedFilesCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task LoadHistoryAsync()
    {
        if (IsChangingHistory) return;

        try
        {
            IsChangingHistory = true;
            ClearRevertResult();
            StatusMessage = UiText.Get("ReviewHistoryLoading");
            await LoadHistoryCoreAsync();
        }
        finally
        {
            IsChangingHistory = false;
        }
    }

    private async Task<bool> LoadHistoryCoreAsync()
    {
        try
        {
            var sessions = ToSessions(await _history.GetBatchesAsync());
            var checkedIds = Sessions.Where(session => session.HasStableIdentities)
                .SelectMany(session => session.CheckedEntries.Select(entry => (session.SessionId, entry.EntryId)))
                .ToHashSet();
            Sessions.Clear();
            foreach (var session in sessions)
            {
                if (checkedIds.Count > 0 && session.HasStableIdentities)
                {
                    foreach (var entry in session.RevertibleEntries)
                        entry.IsChecked = checkedIds.Contains((session.SessionId, entry.EntryId));
                }
                Sessions.Add(session);
            }

            IsEmpty = Sessions.Count == 0;
            RefreshFilteredSessions();
            ShowSessionStatus();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load rename history");
            StatusMessage = ex is TimeoutException
                ? UiText.Get("ReviewHistoryBusy")
                : UiText.Get("ReviewHistoryLoadError");
            return false;
        }
    }

    private void ShowSessionStatus()
    {
        _sessionStatus = IsEmpty
            ? UiText.Get("ReviewHistoryEmpty")
            : SelectedSession is { HasStableIdentities: true, RevertibleEntryCount: 0 }
                ? UiText.Get("ReviewSessionNoFiles")
                : FormatHistorySummary(Sessions.Count, Sessions.Sum(session => session.FileCount));
        StatusMessage = _sessionStatus;
    }

    [RelayCommand(CanExecute = nameof(CanStartSessionRevert))]
    private Task RevertSelectedAsync() => RevertEntriesAsync(HistoryRevertScope.Session);

    [RelayCommand(CanExecute = nameof(CanStartCheckedRevert))]
    private Task RevertCheckedFilesAsync() => RevertEntriesAsync(HistoryRevertScope.CheckedFiles);

    private async Task RevertEntriesAsync(HistoryRevertScope scope)
    {
        if (IsChangingHistory || SelectedSession is not { HasStableIdentities: true } session)
            return;

        var checkedOnly = scope == HistoryRevertScope.CheckedFiles;
        var entries = checkedOnly ? session.CheckedEntries : session.RevertibleEntries;
        if (entries.Count == 0) return;

        var entryIds = entries.Select(entry => entry.EntryId).ToArray();
        var confirm = checkedOnly ? _confirmRevertCheckedFiles : _confirmRevertSession;
        try
        {
            _revertingScope = scope;
            IsChangingHistory = true;
            if (!await confirm(session, entries)) return;

            // Cancel leaves the prior result alone. Once confirmed, close it even if
            // the scope changed or the journal lock subsequently times out.
            ClearRevertResult();
            if (SelectedSession != session ||
                (checkedOnly && !session.CheckedEntries.Select(entry => entry.EntryId).SequenceEqual(entryIds)))
            {
                return;
            }

            var result = await _undoService.UndoSessionAsync(session.SessionId, entryIds);
            var auditFailed = _auditLog is not null &&
                !await GuiRenameAudit.AppendUndoAsync(_auditLog, _logger, session, result);
            var refreshed = await LoadHistoryCoreAsync();
            PublishRevertResult(result, entryIds, refreshed, auditFailed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not revert history session {SessionId}", session.SessionId);
            ClearRevertResult();
            LastUndoSummary = UiText.Get("ReviewRevertFailed");
            SetRevertResult(
                InfoBarSeverity.Error,
                UiText.Get("ReviewRevertFailedTitle"),
                ex switch
                {
                    TimeoutException => UiText.Get("ReviewRevertBusy"),
                    InvalidOperationException when ex.Message.EndsWith("no files were reverted.", StringComparison.Ordinal) =>
                        UiText.Get("ReviewRevertInvalidSelection"),
                    IOException or UnauthorizedAccessException =>
                        UiText.Get("ReviewRevertAccessError"),
                    _ => UiText.Get("ReviewRevertRetry")
                });
        }
        finally
        {
            _revertingScope = null;
            IsChangingHistory = false;
        }

        RevertCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void PublishRevertResult(UndoSessionResult result, Guid[] entryIds, bool refreshed, bool auditFailed)
    {
        foreach (var entry in result.Entries)
        {
            LastUndoResults.Add(entry.Success
                ? UiText.Format("ReviewFileReverted", Path.GetFileName(entry.NewPath), GetRevertReason(entry))
                : UiText.Format("ReviewFileNotUndone", Path.GetFileName(entry.NewPath), GetRevertReason(entry)));
        }

        var complete = result.Entries.Count == entryIds.Length &&
            entryIds.ToHashSet().SetEquals(result.Entries.Select(entry => entry.EntryId));
        LastRevertSucceeded = refreshed && complete && result.NotUndoneCount == 0;
        var summary = FormatUndoSummary(result);
        if (!refreshed)
            summary += " " + UiText.Get("ReviewHistoryOutOfDate");
        else if (!complete && HasUndoResults)
            summary += " " + UiText.Get("ReviewVerifyRemaining");
        if (auditFailed)
            summary += " " + UiText.Get("HomeAuditWarning");
        LastUndoSummary = summary;
        SetRevertResult(
            LastRevertSucceeded && !auditFailed ? InfoBarSeverity.Success :
                result.NotUndoneCount > 0 ? InfoBarSeverity.Error : InfoBarSeverity.Warning,
            LastRevertSucceeded ? UiText.Get("ReviewRevertComplete") : UiText.Get("ReviewRevertIncomplete"),
            LastUndoResults.Count == 1 ? $"{summary}{Environment.NewLine}{LastUndoResults[0]}" : summary);
    }

#if !MEDIAMATH_TESTS
    [RelayCommand(CanExecute = nameof(CanExportHistory))]
    private async Task ExportAsync()
    {
        try
        {
            var picker = new FileSavePicker();
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeChoices.Add("JSON", [".json"]);
            picker.FileTypeChoices.Add("CSV", [".csv"]);
            picker.SuggestedFileName = $"MediaMatch_History_{DateTime.Now:yyyyMMdd_HHmmss}";

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            var format = file.FileType.Equals(".csv", StringComparison.OrdinalIgnoreCase)
                ? RenameHistoryExportFormat.Csv : RenameHistoryExportFormat.Json;
            await File.WriteAllTextAsync(file.Path, await _history.ExportAsync(format));

            StatusMessage = UiText.Format("ReviewHistoryExported", file.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not export history");
            StatusMessage = UiText.Get("ReviewHistoryExportError");
        }
    }

#endif

    [RelayCommand(CanExecute = nameof(CanClearHistory))]
    private async Task ClearHistoryAsync()
    {
        if (!CanClearHistory) return;

        try
        {
            IsChangingHistory = true;
            if (!await _confirmClearHistory()) return;

            ClearRevertResult();
            await _history.ClearAsync();

            Sessions.Clear();
            FilteredSessions.Clear();
            SelectedSession = null;
            IsEmpty = true;
            SearchText = string.Empty;
            OnPropertyChanged(nameof(HasNoSearchResults));
            StatusMessage = UiText.Get("ReviewHistoryCleared");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not clear history");
            ClearRevertResult();
            StatusMessage = UiText.Get("ReviewHistoryClearError");
        }
        finally
        {
            IsChangingHistory = false;
        }
    }

    [RelayCommand]
    private async Task RevealEntry(HistoryEntryViewModel? entry)
    {
        if (entry is null) return;

        try
        {
            if (!await _revealEntry(entry))
                throw new IOException($"Windows could not reveal {entry.NewFileName}.");
            StatusMessage = UiText.Format("ReviewRevealedInExplorer", entry.NewFileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reveal history entry");
            StatusMessage = UiText.Format("ReviewRevealError", entry.NewFileName);
        }
    }

#if !MEDIAMATH_TESTS
    private static Task<bool> RevealEntryAsync(HistoryEntryViewModel entry) =>
        FileExplorerService.RevealAsync(entry.NewPath);

    private async Task<bool> ConfirmClearHistoryAsync()
    {
        var dialog = new ContentDialog
        {
            Title = UiText.Get("ReviewClearHistory"),
            Content = UiText.Get("ReviewClearHistoryPrompt"),
            SecondaryButtonText = UiText.Get("ReviewClear"),
            CloseButtonText = UiText.Get("ReviewCancel"),
            DefaultButton = ContentDialogButton.Close
        };

        AutomationProperties.SetAutomationId(dialog, "ClearHistoryDialog");
        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Secondary;
    }

    private async Task<bool> ConfirmRevertSessionAsync(
        HistorySessionViewModel session,
        IReadOnlyList<HistoryEntryViewModel> entries)
    {
        var dialog = new ContentDialog
        {
            Title = UiText.Get("ReviewRevertSession"),
            Content = CreateRevertConfirmation(
                entries.Count == 1
                    ? UiText.Format("ReviewRevertSessionOne", entries.Count)
                    : UiText.Format("ReviewRevertSessionMany", entries.Count),
                entries,
                HistoryRevertScope.Session),
            PrimaryButtonText = UiText.Get("ReviewRevertSession"),
            CloseButtonText = UiText.Get("ReviewCancel"),
            DefaultButton = ContentDialogButton.Close
        };

        AutomationProperties.SetAutomationId(dialog, "RevertSessionDialog");
        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmRevertCheckedFilesAsync(
        HistorySessionViewModel session,
        IReadOnlyList<HistoryEntryViewModel> entries)
    {
        var dialog = new ContentDialog
        {
            Title = UiText.Format("ReviewRevertChecked", entries.Count),
            Content = CreateRevertConfirmation(
                entries.Count == 1
                    ? UiText.Format("ReviewRevertCheckedOne", entries.Count)
                    : UiText.Format("ReviewRevertCheckedMany", entries.Count),
                entries,
                HistoryRevertScope.CheckedFiles),
            PrimaryButtonText = entries.Count == 1
                ? UiText.Format("ReviewRevertOne", entries.Count)
                : UiText.Format("ReviewRevertMany", entries.Count),
            CloseButtonText = UiText.Get("ReviewCancel"),
            DefaultButton = ContentDialogButton.Close
        };

        AutomationProperties.SetAutomationId(dialog, $"RevertCheckedFiles{entries.Count}Dialog");
        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }
#else
    private static Task<bool> RevealEntryAsync(HistoryEntryViewModel entry) =>
        Task.FromResult(false);

    private static Task<bool> ConfirmClearHistoryAsync() =>
        Task.FromResult(false);

    private static Task<bool> ConfirmRevertSessionAsync(
        HistorySessionViewModel session,
        IReadOnlyList<HistoryEntryViewModel> entries) =>
        Task.FromResult(false);

    private static Task<bool> ConfirmRevertCheckedFilesAsync(
        HistorySessionViewModel session,
        IReadOnlyList<HistoryEntryViewModel> entries) =>
        Task.FromResult(false);
#endif

#if !MEDIAMATH_TESTS
    private IDialogService GetDialogService() =>
        _dialogService ?? App.GetService<IDialogService>();
#endif

    /// <summary>
    /// Groups journal entries by stable session identity, with timestamp grouping only
    /// for legacy records that do not have an identity.
    /// </summary>
    internal static IReadOnlyList<HistorySessionViewModel> GroupIntoSessions(IReadOnlyList<UndoEntry> entries) =>
        ToSessions(RenameHistoryService.Group(entries));

    private static IReadOnlyList<HistorySessionViewModel> ToSessions(IReadOnlyList<RenameHistoryBatch> batches) =>
        batches.Select(batch => new HistorySessionViewModel(batch.Entries)).ToArray();

    internal static string FormatUndoSummary(UndoSessionResult result)
    {
        if (result.Entries.Count == 0)
            return UiText.Get("ReviewNoFilesReverted");

        var summary = result.SucceededCount == 1
            ? UiText.Format("ReviewRevertedOne", result.SucceededCount)
            : UiText.Format("ReviewRevertedMany", result.SucceededCount);
        return result.NotUndoneCount == 0
            ? UiText.Format("ReviewUndoSummary", summary)
            : UiText.Format("ReviewUndoPartialSummary", summary, result.NotUndoneCount);
    }

    internal static string FormatHistorySummary(int sessionCount, int operationCount) =>
        UiText.Format("ReviewHistorySummary",
            sessionCount == 1
                ? UiText.Format("ReviewSessionOne", sessionCount)
                : UiText.Format("ReviewSessionMany", sessionCount),
            operationCount == 1
                ? UiText.Format("ReviewOperationOne", operationCount)
                : UiText.Format("ReviewOperationMany", operationCount));

    internal static string FormatRevertConfirmation(
        string prompt,
        IReadOnlyList<HistoryEntryViewModel> entries,
        HistoryRevertScope scope)
    {
        var paths = entries.Select(entry =>
            $"{entry.OriginalPath}{Environment.NewLine}→ {entry.NewPath}");
        var scopeDescription = scope switch
        {
            HistoryRevertScope.Session =>
                UiText.Get("ReviewSessionScope"),
            HistoryRevertScope.CheckedFiles =>
                UiText.Get("ReviewCheckedScope"),
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null)
        };
        return $"{prompt}{Environment.NewLine}{Environment.NewLine}" +
            string.Join($"{Environment.NewLine}{Environment.NewLine}", paths) +
            Environment.NewLine + Environment.NewLine +
            scopeDescription + " " + UiText.Get("ReviewOtherSessionsUnchanged");
    }

    private void RefreshFilteredSessions()
    {
        var selected = SelectedSession;
        FilteredSessions.Clear();
        foreach (var session in Sessions.Where(MatchesSearch))
            FilteredSessions.Add(session);

        SelectedSession = FilteredSessions.FirstOrDefault(session =>
            session == selected || (session.SessionId != Guid.Empty && session.SessionId == selected?.SessionId))
            ?? FilteredSessions.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoSearchResults));
    }

    private bool MatchesSearch(HistorySessionViewModel session)
    {
        if (string.IsNullOrWhiteSpace(SearchText))
            return true;

        var search = SearchText.Trim();
        return session.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)
            || session.MediaType.Contains(search, StringComparison.OrdinalIgnoreCase)
            || session.FormattedTimestamp.Contains(search, StringComparison.OrdinalIgnoreCase)
            || session.Entries.Any(entry =>
                entry.OriginalPath.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.NewPath.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    private string GetRevertReason(UndoEntryResult entry)
    {
        // Only known diagnostic strings are safe to display or announce.
        var reason = entry.Reason switch
        {
            "Destination is missing." => UiText.Get("ReviewDestinationMissing"),
            "Destination changed after it was created." => UiText.Get("ReviewDestinationChanged"),
            "Destination changed after copy." => UiText.Get("ReviewCopyChanged"),
            "Original path is no longer free." => UiText.Get("ReviewOriginalPathOccupied"),
            "Destination identity was not recorded; unsafe to delete." => UiText.Get("ReviewDestinationUnverified"),
            "Original source is missing; unsafe to remove the destination." => UiText.Get("ReviewSourceMissing"),
            "Moved destination back to the original path." => UiText.Get("ReviewDestinationRestored"),
            "Removed the unchanged destination; original preserved." => UiText.Get("ReviewDestinationRemoved"),
            "Undo completed; the filesystem state was verified." => UiText.Get("ReviewUndoVerified"),
            _ => null
        };
        if (reason is not null)
            return reason;

        if (entry.Success)
            return UiText.Get("ReviewUndoCompleted");

        _logger.LogWarning("Could not revert history entry {EntryId}: {Reason}", entry.EntryId, entry.Reason);
        return entry.Reason.StartsWith("Undo failed. Temporary path retained", StringComparison.Ordinal)
            ? UiText.Get("ReviewTemporaryFile")
            : UiText.Get("ReviewFileAccess");
    }

    private void SetRevertResult(
        InfoBarSeverity severity,
        string title,
        string message)
    {
        RevertResultSeverity = severity;
        RevertResultTitle = title;
        RevertResultMessage = message;
        IsRevertResultOpen = true;
    }

    private void ClearRevertResult()
    {
        LastRevertSucceeded = false;
        IsRevertResultOpen = false;
        RevertResultSeverity = InfoBarSeverity.Informational;
        RevertResultTitle = string.Empty;
        RevertResultMessage = string.Empty;
        LastUndoSummary = string.Empty;
        if (HasUndoResults)
            LastUndoResults.Clear();
    }

#if !MEDIAMATH_TESTS
    private static ScrollViewer CreateRevertConfirmation(
        string prompt,
        IReadOnlyList<HistoryEntryViewModel> entries,
        HistoryRevertScope scope)
    {
        var scroller = new ScrollViewer
        {
            MaxHeight = 420,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            Content = new TextBlock
            {
                Text = FormatRevertConfirmation(prompt, entries, scope),
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap
            }
        };
        AutomationProperties.SetName(scroller, UiText.Get("ReviewFilesToRevert"));
        return scroller;
    }
#endif
}

internal enum HistoryRevertScope
{
    Session,
    CheckedFiles
}
