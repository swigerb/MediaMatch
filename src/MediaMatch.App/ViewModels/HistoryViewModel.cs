using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
#if !MEDIAMATH_TESTS
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the History page — shows rename operation history grouped into sessions,
/// with revert, export, and clear capabilities.
/// </summary>
public partial class HistoryViewModel : ViewModelBase
{
    private static readonly TimeSpan SessionGap = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IUndoService _undoService;
    private readonly ILogger<HistoryViewModel> _logger;
    private readonly Func<Task<bool>> _confirmClearHistory;
    private readonly Func<HistorySessionViewModel, Task<bool>> _confirmRevertSession;
    private readonly Func<HistoryEntryViewModel, Task<bool>> _revealEntry;
    private string? _sessionStatus;
    private bool _isRefreshingAfterRevert;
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

    // The journal locks individual calls, not the whole revert, reload and result publication.
    // Keep the other command unavailable from confirmation through completion.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClearHistory))]
    [NotifyCanExecuteChangedFor(nameof(ClearHistoryCommand))]
    private partial bool IsReverting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRevertSelected))]
    [NotifyCanExecuteChangedFor(nameof(RevertSelectedCommand))]
    private partial bool IsClearingHistory { get; set; }

    private bool IsChangingHistory => IsReverting || IsClearingHistory;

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

    /// <summary>Whether the current result is a complete revert with refreshed history.</summary>
    internal bool LastRevertSucceeded { get; private set; }

    /// <summary>Gets a value indicating whether the current search has no matches.</summary>
    public bool HasNoSearchResults => HasHistory && FilteredSessions.Count == 0;

    /// <summary>Gets a value indicating whether history can be cleared.</summary>
    public bool CanClearHistory => HasHistory && !IsReverting;

    /// <summary>Gets a value indicating whether history can be exported.</summary>
    public bool CanExportHistory => HasHistory;

    /// <summary>Whether the selected session can be reverted now.</summary>
    public bool CanRevertSelected => !IsClearingHistory && HasRevertibleSelection;

    private bool HasRevertibleSelection =>
        SelectedSession is { } session && session.SessionId != Guid.Empty && CountRevertible(session) > 0;

    /// <summary>Gets a value indicating whether the selection is a legacy, identity-less session.</summary>
    public bool HasLegacySelection =>
        SelectedSession is not null && SelectedSession.SessionId == Guid.Empty;

    /// <summary>Gets or sets the status message displayed on the History page.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "Loading history…";

    // The result header announces its summary. The footer owns all other status changes.
    internal string StatusAnnouncement => StatusMessage == LastUndoSummary ? string.Empty : StatusMessage;

    private string HistorySummary
    {
        get
        {
            if (IsEmpty) return "No rename history found.";
            if (SelectedSession is not null && !HasLegacySelection && !HasRevertibleSelection)
                return "This session has no operations to revert.";
            return FormatHistorySummary(Sessions.Count, Sessions.Sum(session => session.FileCount));
        }
    }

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
        Func<HistorySessionViewModel, Task<bool>>? confirmRevertSession = null,
        Func<HistoryEntryViewModel, Task<bool>>? revealEntry = null,
#if !MEDIAMATH_TESTS
        IDialogService? dialogService = null,
#endif
        ILogger<HistoryViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(undoService);
        _undoService = undoService;
        _logger = logger ?? NullLogger<HistoryViewModel>.Instance;
#if !MEDIAMATH_TESTS
        _dialogService = dialogService;
#endif
        _confirmClearHistory = confirmClearHistory ?? ConfirmClearHistoryAsync;
        _confirmRevertSession = confirmRevertSession ?? ConfirmRevertSessionAsync;
        _revealEntry = revealEntry ?? RevealEntryAsync;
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
        OnPropertyChanged(nameof(SelectedSessionEntries));
        OnPropertyChanged(nameof(CanRevertSelected));
        OnPropertyChanged(nameof(HasLegacySelection));
        RevertSelectedCommand.NotifyCanExecuteChanged();
    }

    private void ShowSessionStatus(string status)
    {
        _sessionStatus = status;
        StatusMessage = status;
    }

    private void ClearRevertResult(string? status = null)
    {
        LastRevertSucceeded = false;
        LastUndoSummary = string.Empty;
        if (HasUndoResults)
            LastUndoResults.Clear();

        // A search or selection change must not dismiss an unrelated status (e.g. a failed load).
        if (status is not null)
        {
            _sessionStatus = null;
            StatusMessage = status;
        }
        else if (StatusMessage == _sessionStatus)
        {
            ShowSessionStatus(HistorySummary);
        }
    }

    [RelayCommand]
    private async Task<bool> LoadHistoryAsync()
    {
        if (!_isRefreshingAfterRevert)
            ClearRevertResult("Loading history…");

        try
        {
            var journal = await _undoService.GetJournalAsync();
            var sessions = GroupIntoSessions(journal);
            Sessions.Clear();
            foreach (var session in sessions)
                Sessions.Add(session);

            IsEmpty = Sessions.Count == 0;
            RefreshFilteredSessions();
            if (!_isRefreshingAfterRevert)
                ShowSessionStatus(HistorySummary);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load rename history");
            StatusMessage = ex is TimeoutException
                ? "History is busy. Wait a moment, then reopen History."
                : "Could not load history. Check folder permissions, then reopen History.";
            return false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRevertSelected))]
    private async Task RevertSelectedAsync()
    {
        var session = SelectedSession;
        if (session is null || IsChangingHistory) return;
        if (!CanRevertSelected)
        {
            ClearRevertResult(string.Empty);
            ShowSessionStatus(HasLegacySelection
                ? "This legacy history session has no stable identity and cannot be safely reverted."
                : HistorySummary);
            return;
        }

        try
        {
            IsReverting = true;
            if (!await _confirmRevertSession(session) || SelectedSession != session) return;

            // Clear both live regions before waiting on the journal, even for identical retries.
            ClearRevertResult(string.Empty);
            var result = await _undoService.UndoSessionAsync(session.SessionId);

            // Reload can change the selection. Publish this attempt only after that settles.
            _isRefreshingAfterRevert = true;
            var refreshed = await LoadHistoryAsync();
            foreach (var entry in result.Entries)
            {
                LastUndoResults.Add(
                    $"{Path.GetFileName(entry.NewPath)}: {(entry.Success ? "Reverted" : "Not undone")} — {GetRevertReason(entry)}");
            }

            var summary = FormatUndoSummary(result);
            LastRevertSucceeded = refreshed && HasUndoResults && result.NotUndoneCount == 0;
            if (HasUndoResults)
                LastUndoSummary = !refreshed && result.SucceededCount > 0
                    ? $"{summary} History may be out of date."
                    : summary;
            if (refreshed)
                ShowSessionStatus(summary);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not revert history session {SessionId}", session.SessionId);
            ClearRevertResult(string.Empty);
            ShowSessionStatus(ex switch
            {
                TimeoutException => "Revert error: History is busy. Wait a moment, then try again.",
                IOException or UnauthorizedAccessException =>
                    "Revert error: Close open files and check folder permissions before trying again.",
                _ => "Revert error: Reopen History and review the session before trying again."
            });
        }
        finally
        {
            _isRefreshingAfterRevert = false;
            IsReverting = false;
        }

        RevertCompleted?.Invoke(this, EventArgs.Empty);
    }

    private string GetRevertReason(UndoEntryResult entry)
    {
        // UndoService may include an exception or a recovery path in its diagnostic reason.
        if (entry.Reason is "Destination is missing." or "Destination changed after it was created."
            or "Destination changed after copy." or "Original path is no longer free."
            or "Destination identity was not recorded; unsafe to delete."
            or "Moved destination back to the original path."
            or "Removed the unchanged destination; original preserved."
            or "Undo completed; the filesystem state was verified.")
            return entry.Reason;

        if (entry.Success)
            return "Undo completed.";

        _logger.LogWarning("Could not revert history entry {EntryId}: {Reason}", entry.EntryId, entry.Reason);
        return entry.Reason.StartsWith("Undo failed. Temporary path retained", StringComparison.Ordinal)
            ? "A temporary file was kept. Check the diagnostic log for its location."
            : "This operation could not be reverted safely. Check the diagnostic log.";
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
            picker.SuggestedFileName = $"MediaMatch_History_{DateTime.Now:yyyyMMdd_HHmmss}";

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            var journal = await _undoService.GetJournalAsync();
            var json = JsonSerializer.Serialize(journal, ExportJsonOptions);
            await File.WriteAllTextAsync(file.Path, json);

            StatusMessage = $"History exported to {file.Name}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not export history");
            StatusMessage = "Export error: Check folder permissions and try again.";
        }
    }

#endif

    [RelayCommand(CanExecute = nameof(CanClearHistory))]
    private async Task ClearHistoryAsync()
    {
        if (IsChangingHistory) return;

        try
        {
            IsClearingHistory = true;
            if (!await _confirmClearHistory()) return;

            ClearRevertResult(string.Empty);
            await _undoService.ClearAsync();

            Sessions.Clear();
            FilteredSessions.Clear();
            SelectedSession = null;
            SearchText = string.Empty;
            IsEmpty = true;
            StatusMessage = "History cleared.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not clear history");
            ClearRevertResult("Clear error: Reopen History and try again.");
        }
        finally
        {
            IsClearingHistory = false;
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
            StatusMessage = $"Revealed {entry.NewFileName} in File Explorer.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reveal history entry");
            StatusMessage = $"Reveal error: Windows could not reveal {entry.NewFileName}.";
        }
    }

#if !MEDIAMATH_TESTS
    private static Task<bool> RevealEntryAsync(HistoryEntryViewModel entry)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "explorer.exe",
            UseShellExecute = true
        };
        startInfo.ArgumentList.Add($"/select,{entry.NewPath}");
        using var process = System.Diagnostics.Process.Start(startInfo);
        return Task.FromResult(process is not null);
    }

    private async Task<bool> ConfirmClearHistoryAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "Clear History",
            Content = "This removes history records only. It will not undo, move, copy, delete, or otherwise change any files. This action cannot be undone.",
            SecondaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Secondary;
    }

    private async Task<bool> ConfirmRevertSessionAsync(HistorySessionViewModel session)
    {
        var count = CountRevertible(session);
        var dialog = new ContentDialog
        {
            Title = "Revert this session?",
            Content = $"Revert {count} operation{(count == 1 ? string.Empty : "s")} from {session.FormattedTimestamp}? Files from other history sessions will not be changed.",
            PrimaryButtonText = "Revert",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }
#else
    private static Task<bool> RevealEntryAsync(HistoryEntryViewModel entry) =>
        Task.FromResult(false);

    private static Task<bool> ConfirmClearHistoryAsync() =>
        Task.FromResult(false);

    private static Task<bool> ConfirmRevertSessionAsync(HistorySessionViewModel session) =>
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
    internal static IReadOnlyList<HistorySessionViewModel> GroupIntoSessions(IReadOnlyList<UndoEntry> entries)
    {
        if (entries.Count == 0) return [];

        var sessions = entries
            .Where(entry => entry.SessionId != Guid.Empty)
            .GroupBy(entry => entry.SessionId)
            .Select(group => new HistorySessionViewModel(group.ToList()))
            .ToList();

        sessions.AddRange(GroupLegacyEntries(entries.Where(entry => entry.SessionId == Guid.Empty).ToList()));
        return sessions.OrderByDescending(session => session.Timestamp).ToList();
    }

    private static int CountRevertible(HistorySessionViewModel session) =>
        session.Entries.Count(entry => entry.State is UndoEntryState.Committed or UndoEntryState.RollbackFailed);

    internal static string FormatUndoSummary(UndoSessionResult result)
    {
        if (result.Entries.Count == 0)
            return "No operations were reverted.";

        var summary = $"Reverted {result.SucceededCount} operation" +
            $"{(result.SucceededCount == 1 ? string.Empty : "s")}";
        return result.NotUndoneCount == 0
            ? $"{summary}."
            : $"{summary}; {result.NotUndoneCount} not undone.";
    }

    internal static string FormatHistorySummary(int sessionCount, int operationCount) =>
        $"{sessionCount} session{(sessionCount == 1 ? string.Empty : "s")}, " +
        $"{operationCount} total operation{(operationCount == 1 ? string.Empty : "s")}";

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

    private static IReadOnlyList<HistorySessionViewModel> GroupLegacyEntries(
        IReadOnlyList<UndoEntry> entries)
    {
        if (entries.Count == 0) return [];

        var sorted = entries.OrderByDescending(e => e.Timestamp).ToList();
        var sessions = new List<HistorySessionViewModel>();
        var currentGroup = new List<UndoEntry> { sorted[0] };

        for (var i = 1; i < sorted.Count; i++)
        {
            var gap = currentGroup[^1].Timestamp - sorted[i].Timestamp;
            if (gap <= SessionGap)
            {
                currentGroup.Add(sorted[i]);
            }
            else
            {
                sessions.Add(new HistorySessionViewModel(currentGroup));
                currentGroup = [sorted[i]];
            }
        }

        sessions.Add(new HistorySessionViewModel(currentGroup));
        return sessions;
    }
}
