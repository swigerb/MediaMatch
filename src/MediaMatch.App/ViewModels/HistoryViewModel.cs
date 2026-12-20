using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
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
    private readonly Func<Task<bool>> _confirmClearHistory;
    private readonly Func<HistorySessionViewModel, Task<bool>> _confirmRevertSession;
    private readonly Func<HistoryEntryViewModel, Task<bool>> _revealEntry;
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

    /// <summary>Gets a value indicating whether the last revert attempt succeeded.</summary>
    internal bool LastRevertSucceeded { get; private set; }

    /// <summary>Gets a value indicating whether the current search has no matches.</summary>
    public bool HasNoSearchResults => HasHistory && FilteredSessions.Count == 0;

    /// <summary>Gets a value indicating whether history can be cleared.</summary>
    public bool CanClearHistory => HasHistory;

    /// <summary>Gets a value indicating whether history can be exported.</summary>
    public bool CanExportHistory => HasHistory;

    /// <summary>Gets a value indicating whether the selected session has a stable identity.</summary>
    public bool CanRevertSelected =>
        SelectedSession is not null && SelectedSession.SessionId != Guid.Empty;

    /// <summary>Gets a value indicating whether the selection is a legacy, identity-less session.</summary>
    public bool HasLegacySelection =>
        SelectedSession is not null && SelectedSession.SessionId == Guid.Empty;

    /// <summary>Gets or sets the status message displayed on the History page.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "Loading history…";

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
        Func<HistoryEntryViewModel, Task<bool>>? revealEntry = null
#if !MEDIAMATH_TESTS
        , IDialogService? dialogService = null
#endif
    )
    {
        ArgumentNullException.ThrowIfNull(undoService);
        _undoService = undoService;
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

    partial void OnSearchTextChanged(string value) => RefreshFilteredSessions();

    partial void OnSelectedSessionChanged(HistorySessionViewModel? value)
    {
        OnPropertyChanged(nameof(SelectedSessionEntries));
        OnPropertyChanged(nameof(CanRevertSelected));
        OnPropertyChanged(nameof(HasLegacySelection));
        RevertSelectedCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task LoadHistoryAsync()
    {
        try
        {
            var journal = await _undoService.GetJournalAsync();
            Sessions.Clear();

            if (journal.Count == 0)
            {
                FilteredSessions.Clear();
                IsEmpty = true;
                StatusMessage = "No rename history found.";
                SelectedSession = null;
                OnPropertyChanged(nameof(HasNoSearchResults));
                return;
            }

            var sessions = GroupIntoSessions(journal);
            foreach (var session in sessions)
            {
                Sessions.Add(session);
            }

            IsEmpty = false;
            RefreshFilteredSessions();
            StatusMessage = FormatHistorySummary(Sessions.Count, journal.Count);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading history: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRevertSelected))]
    private async Task RevertSelectedAsync()
    {
        var session = SelectedSession;
        if (session is null) return;
        if (session.SessionId == Guid.Empty)
        {
            StatusMessage = "This legacy history session has no stable identity and cannot be safely reverted.";
            return;
        }

        if (!await _confirmRevertSession(session)) return;

        // A confirmed attempt owns the results surface, even while the journal is busy.
        LastRevertSucceeded = false;
        LastUndoResults.Clear();
        LastUndoSummary = string.Empty;
        StatusMessage = "Reverting selected session…";
        try
        {
            var result = await _undoService.UndoSessionAsync(session.SessionId);
            LastRevertSucceeded = result.NotUndoneCount == 0;
            foreach (var entry in result.Entries)
            {
                LastUndoResults.Add(
                    $"{Path.GetFileName(entry.NewPath)}: {(entry.Success ? "Reverted" : "Not undone")} — {entry.Reason}");
            }

            var revertSummary = FormatUndoSummary(result);
            LastUndoSummary = revertSummary;

            await LoadHistoryAsync();
            StatusMessage = revertSummary;
        }
        catch (Exception ex)
        {
            LastRevertSucceeded = false;
            LastUndoResults.Clear();
            LastUndoSummary = string.Empty;
            StatusMessage = ex is TimeoutException
                ? "Revert error: History is busy. Wait a moment, then try again."
                : $"Revert error: {ex.Message}";
        }
        RevertCompleted?.Invoke(this, EventArgs.Empty);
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
            StatusMessage = $"Export error: {ex.Message}";
        }
    }

#endif

    [RelayCommand(CanExecute = nameof(CanClearHistory))]
    private async Task ClearHistoryAsync()
    {
        try
        {
            if (!await _confirmClearHistory()) return;

            await _undoService.ClearAsync();

            Sessions.Clear();
            FilteredSessions.Clear();
            SelectedSession = null;
            LastUndoResults.Clear();
            LastUndoSummary = string.Empty;
            SearchText = string.Empty;
            IsEmpty = true;
            StatusMessage = "History cleared.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Clear error: {ex.Message}";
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
            StatusMessage = $"Reveal error: {ex.Message}";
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
        var dialog = new ContentDialog
        {
            Title = "Revert this session?",
            Content = $"Revert {session.FileCount} operation{(session.FileCount == 1 ? string.Empty : "s")} from {session.FormattedTimestamp}? Files from other history sessions will not be changed.",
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

    internal static string FormatUndoSummary(UndoSessionResult result)
    {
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

        SelectedSession = selected is not null && FilteredSessions.Contains(selected)
            ? selected
            : FilteredSessions.FirstOrDefault();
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
