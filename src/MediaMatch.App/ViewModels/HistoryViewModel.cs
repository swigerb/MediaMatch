using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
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
    private readonly Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>
        _confirmRevertSession;
    private readonly Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>
        _confirmRevertCheckedFiles;
    private readonly Func<HistoryEntryViewModel, Task<bool>> _revealEntry;
    private HistorySessionViewModel? _observedSelectionSession;
    private bool _preserveRevertResultDuringHistoryLoad;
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

    /// <summary>Gets or sets whether the latest revert result is visible.</summary>
    [ObservableProperty]
    public partial bool IsRevertResultOpen { get; set; }

    /// <summary>Gets or sets the semantic severity of the latest revert result.</summary>
    [ObservableProperty]
    public partial Microsoft.UI.Xaml.Controls.InfoBarSeverity RevertResultSeverity { get; set; } =
        Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational;

    /// <summary>Gets or sets the heading for the latest revert result.</summary>
    [ObservableProperty]
    public partial string RevertResultTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the detailed message for the latest revert result.</summary>
    [ObservableProperty]
    public partial string RevertResultMessage { get; set; } = string.Empty;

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
        SelectedSession?.HasStableIdentities == true &&
        SelectedSession.RevertibleEntryCount > 0;

    /// <summary>Gets a value indicating whether checked files can be reverted.</summary>
    public bool CanRevertCheckedFiles =>
        CanRevertSelected &&
        SelectedSession!.CheckedEntries.Count > 0;

    /// <summary>Gets the number of checked files in the selected session.</summary>
    public int CheckedEntryCount => SelectedSession?.CheckedEntries.Count ?? 0;

    /// <summary>Gets the scoped revert action label.</summary>
    public string RevertCheckedFilesLabel =>
        $"Revert Checked Files ({CheckedEntryCount})";

    /// <summary>Gets the selected-session checkbox count.</summary>
    public string CheckedSelectionSummary =>
        $"{CheckedEntryCount} of {SelectedSession?.RevertibleEntryCount ?? 0} checked";

    /// <summary>Gets a value indicating whether the selection is a legacy, identity-less session.</summary>
    public bool HasLegacySelection =>
        SelectedSession is not null && !SelectedSession.HasStableIdentities;

    /// <summary>Gets plain-language guidance for entries without safe stable identities.</summary>
    public string LegacySelectionMessage =>
        "This history has missing or ambiguous file identities. Revert is disabled because " +
        "MediaMatch cannot safely determine the exact files. Clear History only if you no longer need these records.";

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
        Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>?
            confirmRevertSession = null,
        Func<HistoryEntryViewModel, Task<bool>>? revealEntry = null,
        Func<HistorySessionViewModel, IReadOnlyList<HistoryEntryViewModel>, Task<bool>>?
            confirmRevertCheckedFiles = null,
        ILogger<HistoryViewModel>? logger = null
#if !MEDIAMATH_TESTS
        , IDialogService? dialogService = null
#endif
    )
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
        if (!_preserveRevertResultDuringHistoryLoad)
            ClearRevertResult();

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
    private Task LoadHistoryAsync() =>
        LoadHistoryCoreAsync(preserveRevertResult: false);

    private async Task LoadHistoryCoreAsync(bool preserveRevertResult)
    {
        var selectedSessionId = SelectedSession?.SessionId;
        var checkedIdsBySession = Sessions
            .Where(session => session.SessionId != Guid.Empty)
            .ToDictionary(
                session => session.SessionId,
                session => session.DisplayEntries
                    .Where(entry => entry.IsChecked)
                    .Select(entry => entry.EntryId)
                    .ToHashSet());
        if (!preserveRevertResult)
            ClearRevertResult();

        _preserveRevertResultDuringHistoryLoad = preserveRevertResult;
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
                if (checkedIdsBySession.TryGetValue(session.SessionId, out var checkedIds))
                {
                    foreach (var entry in session.DisplayEntries)
                        entry.IsChecked =
                            entry.IsRevertible &&
                            checkedIds.Contains(entry.EntryId);
                }
                Sessions.Add(session);
            }

            IsEmpty = false;
            RefreshFilteredSessions();
            if (selectedSessionId is { } stableSessionId && stableSessionId != Guid.Empty)
            {
                SelectedSession = FilteredSessions.FirstOrDefault(
                    session => session.SessionId == stableSessionId) ??
                    FilteredSessions.FirstOrDefault();
            }
            StatusMessage = FormatHistorySummary(Sessions.Count, journal.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load rename history");
            StatusMessage = ex is TimeoutException
                ? "History is busy. Wait a moment, then reopen History."
                : "Couldn’t load history. Check file permissions, then reopen History.";
        }
        finally
        {
            _preserveRevertResultDuringHistoryLoad = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRevertSelected))]
    private async Task RevertSelectedAsync()
    {
        var session = SelectedSession;
        if (session is null || !session.HasStableIdentities)
            return;

        var entries = session.RevertibleEntries.ToList();
        if (entries.Count == 0 || !await _confirmRevertSession(session, entries))
            return;

        await RevertEntriesAsync(session, entries);
    }

    [RelayCommand(CanExecute = nameof(CanRevertCheckedFiles))]
    private async Task RevertCheckedFilesAsync()
    {
        var session = SelectedSession;
        var selectedEntries = session?.CheckedEntries.ToList();
        if (session is null ||
            !session.HasStableIdentities ||
            selectedEntries is null ||
            selectedEntries.Count == 0)
        {
            return;
        }

        if (!await _confirmRevertCheckedFiles(session, selectedEntries))
            return;

        await RevertEntriesAsync(session, selectedEntries);
    }

    private async Task RevertEntriesAsync(
        HistorySessionViewModel session,
        IReadOnlyList<HistoryEntryViewModel> entries)
    {
        try
        {
            var entryIds = entries.Select(entry => entry.EntryId).ToList();
            var result = await _undoService.UndoSessionAsync(
                session.SessionId,
                entryIds);
            LastRevertSucceeded = result.NotUndoneCount == 0;
            LastUndoResults.Clear();
            foreach (var entry in result.Entries)
            {
                LastUndoResults.Add(
                    $"{Path.GetFileName(entry.NewPath)}: {(entry.Success ? "Reverted" : "Not undone")} — {GetRevertReason(entry)}");
            }

            var revertSummary = FormatUndoSummary(result);
            LastUndoSummary = revertSummary;
            SetRevertResult(
                result.NotUndoneCount == 0
                    ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success
                    : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error,
                result.NotUndoneCount == 0 ? "Revert complete" : "Revert incomplete",
                FormatRevertResultMessage(revertSummary, LastUndoResults));

            await LoadHistoryCoreAsync(preserveRevertResult: true);
            RevertCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not revert history session {SessionId}", session.SessionId);
            LastRevertSucceeded = false;
            LastUndoResults.Clear();
            LastUndoSummary = "Revert failed.";
            SetRevertResult(
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error,
                "Revert failed",
                ex switch
                {
                    TimeoutException => "History is busy. Wait a moment, then try again.",
                    InvalidOperationException when ex.Message.EndsWith("no files were reverted.", StringComparison.Ordinal) =>
                        "The selection is no longer valid; no files were reverted. Reopen History and select the files again.",
                    IOException or UnauthorizedAccessException =>
                        "Close any open files and check folder permissions. Reopen History to review the files before retrying.",
                    _ => "Reopen History and check which files still need to be reverted before trying again."
                });
            RevertCompleted?.Invoke(this, EventArgs.Empty);
        }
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
            ClearRevertResult();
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

    private async Task<bool> ConfirmRevertSessionAsync(
        HistorySessionViewModel session,
        IReadOnlyList<HistoryEntryViewModel> entries)
    {
        var dialog = new ContentDialog
        {
            Title = "Revert Session",
            Content = CreateRevertConfirmation(
                $"Revert all {entries.Count} file{(entries.Count == 1 ? string.Empty : "s")} currently available in this session?",
                entries,
                HistoryRevertScope.Session),
            PrimaryButtonText = "Revert Session",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmRevertCheckedFilesAsync(
        HistorySessionViewModel session,
        IReadOnlyList<HistoryEntryViewModel> entries)
    {
        var dialog = new ContentDialog
        {
            Title = $"Revert Checked Files ({entries.Count})",
            Content = CreateRevertConfirmation(
                $"Revert only these {entries.Count} checked file{(entries.Count == 1 ? string.Empty : "s")}?",
                entries,
                HistoryRevertScope.CheckedFiles),
            PrimaryButtonText = $"Revert {entries.Count} File{(entries.Count == 1 ? string.Empty : "s")}",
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
        var summary = $"Reverted {result.SucceededCount} file" +
            $"{(result.SucceededCount == 1 ? string.Empty : "s")}";
        return result.NotUndoneCount == 0
            ? $"{summary}."
            : $"{summary}; {result.NotUndoneCount} not undone.";
    }

    internal static string FormatHistorySummary(int sessionCount, int operationCount) =>
        $"{sessionCount} session{(sessionCount == 1 ? string.Empty : "s")}, " +
        $"{operationCount} total operation{(operationCount == 1 ? string.Empty : "s")}";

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
                "Every revertible file listed above is included in this session action, even if its checkbox is unchecked.",
            HistoryRevertScope.CheckedFiles =>
                "Only the checked files listed above are included. Unchecked entries in this session will not be changed.",
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null)
        };
        return $"{prompt}{Environment.NewLine}{Environment.NewLine}" +
            string.Join($"{Environment.NewLine}{Environment.NewLine}", paths) +
            Environment.NewLine + Environment.NewLine +
            scopeDescription +
            " Files from other history sessions will not be changed.";
    }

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

    private string GetRevertReason(UndoEntryResult entry)
    {
        // UndoService can return a caught filesystem exception as a per-file result.
        if (entry.Success || (!entry.Reason.StartsWith("Undo failed", StringComparison.Ordinal) &&
                              entry.Reason.IndexOfAny(['/', '\\']) < 0))
            return entry.Reason;

        _logger.LogWarning("Could not revert history entry {EntryId}: {Reason}", entry.EntryId, entry.Reason);
        return entry.Reason.StartsWith("Undo failed. Temporary path retained", StringComparison.Ordinal)
            ? "A temporary file was kept. Check the diagnostic log for its location before retrying."
            : "Check that the file is accessible and that you have permission to change it.";
    }

    private void SetRevertResult(
        Microsoft.UI.Xaml.Controls.InfoBarSeverity severity,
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
        IsRevertResultOpen = false;
        RevertResultTitle = string.Empty;
        RevertResultMessage = string.Empty;
        LastUndoSummary = string.Empty;
        LastUndoResults.Clear();
    }

    private static string FormatRevertResultMessage(
        string summary,
        IReadOnlyList<string> results) =>
        string.IsNullOrEmpty(summary)
            ? string.Join(Environment.NewLine, results)
            : string.Join(
                Environment.NewLine,
                new[] { summary }.Concat(results));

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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            scroller,
            "Files to revert");
        return scroller;
    }
#endif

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

internal enum HistoryRevertScope
{
    Session,
    CheckedFiles
}
