using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
#if !MEDIAMATH_TESTS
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
    public partial bool IsRevertResultOpen { get; set; }

    /// <summary>Gets or sets the semantic severity of the latest revert result.</summary>
    [ObservableProperty]
    public partial InfoBarSeverity RevertResultSeverity { get; set; } = InfoBarSeverity.Informational;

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
            StatusMessage = "Loading history…";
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
            var journal = await _undoService.GetJournalAsync();
            var sessions = GroupIntoSessions(journal);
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
                ? "History is busy. Wait a moment, then reopen History."
                : "Couldn’t load history. Check file permissions, then reopen History.";
            return false;
        }
    }

    private void ShowSessionStatus()
    {
        _sessionStatus = IsEmpty
            ? "No rename history found."
            : SelectedSession is { HasStableIdentities: true, RevertibleEntryCount: 0 }
                ? "This session has no files to revert."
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
            var refreshed = await LoadHistoryCoreAsync();
            PublishRevertResult(result, entryIds, refreshed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not revert history session {SessionId}", session.SessionId);
            ClearRevertResult();
            LastUndoSummary = "Revert failed.";
            SetRevertResult(
                InfoBarSeverity.Error,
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
        }
        finally
        {
            _revertingScope = null;
            IsChangingHistory = false;
        }

        RevertCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void PublishRevertResult(UndoSessionResult result, Guid[] entryIds, bool refreshed)
    {
        foreach (var entry in result.Entries)
        {
            LastUndoResults.Add(
                $"{Path.GetFileName(entry.NewPath)}: {(entry.Success ? "Reverted" : "Not undone")} — {GetRevertReason(entry)}");
        }

        var complete = result.Entries.Count == entryIds.Length &&
            entryIds.ToHashSet().SetEquals(result.Entries.Select(entry => entry.EntryId));
        LastRevertSucceeded = refreshed && complete && result.NotUndoneCount == 0;
        var summary = FormatUndoSummary(result);
        if (!refreshed)
            summary += " History may be out of date. Reopen History to verify the files.";
        else if (!complete && HasUndoResults)
            summary += " Reopen History to verify the remaining files.";
        LastUndoSummary = summary;
        SetRevertResult(
            LastRevertSucceeded ? InfoBarSeverity.Success :
                result.NotUndoneCount > 0 ? InfoBarSeverity.Error : InfoBarSeverity.Warning,
            LastRevertSucceeded ? "Revert complete" : "Revert incomplete",
            FormatRevertResultMessage(summary, LastUndoResults));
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
        if (!CanClearHistory) return;

        try
        {
            IsChangingHistory = true;
            if (!await _confirmClearHistory()) return;

            ClearRevertResult();
            await _undoService.ClearAsync();

            Sessions.Clear();
            FilteredSessions.Clear();
            SelectedSession = null;
            IsEmpty = true;
            SearchText = string.Empty;
            OnPropertyChanged(nameof(HasNoSearchResults));
            StatusMessage = "History cleared.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not clear history");
            ClearRevertResult();
            StatusMessage = "Clear error: Reopen History and try again.";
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
        if (result.Entries.Count == 0)
            return "No files were reverted.";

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
        if (entry.Reason is "Destination is missing." or "Destination changed after it was created."
            or "Destination changed after copy." or "Original path is no longer free."
            or "Destination identity was not recorded; unsafe to delete."
            or "Original source is missing; unsafe to remove the destination."
            or "Moved destination back to the original path."
            or "Removed the unchanged destination; original preserved."
            or "Undo completed; the filesystem state was verified.")
            return entry.Reason;

        if (entry.Success)
            return "Undo completed.";

        _logger.LogWarning("Could not revert history entry {EntryId}: {Reason}", entry.EntryId, entry.Reason);
        return entry.Reason.StartsWith("Undo failed. Temporary path retained", StringComparison.Ordinal)
            ? "A temporary file was kept. Check the diagnostic log for its location before retrying."
            : "Check file access and folder permissions. Check the diagnostic log for details.";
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
