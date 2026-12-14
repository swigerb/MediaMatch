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
#if !MEDIAMATH_TESTS
    private readonly IDialogService? _dialogService;
#endif

    /// <summary>Gets the collection of history sessions.</summary>
    public ObservableCollection<HistorySessionViewModel> Sessions { get; } = [];

    /// <summary>Gets the per-entry outcomes from the latest selected-session revert.</summary>
    public ObservableCollection<string> LastUndoResults { get; } = [];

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

    /// <summary>Gets a value indicating whether the selected session has a stable identity.</summary>
    public bool CanRevertSelected =>
        SelectedSession is not null && SelectedSession.SessionId != Guid.Empty;

    /// <summary>Gets a value indicating whether the selection is a legacy, identity-less session.</summary>
    public bool HasLegacySelection =>
        SelectedSession is not null && SelectedSession.SessionId == Guid.Empty;

    /// <summary>Gets or sets the status message displayed on the History page.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "Loading history…";

    /// <summary>Gets the undo entries for the currently selected session.</summary>
    public IReadOnlyList<UndoEntry> SelectedSessionEntries =>
        SelectedSession?.Entries ?? Array.Empty<UndoEntry>();

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryViewModel"/> class.
    /// </summary>
    /// <param name="undoService">The undo service used to load and revert history.</param>
    /// <param name="confirmClearHistory">Optional clear-history confirmation used by tests.</param>
    public HistoryViewModel(
        IUndoService undoService,
        Func<Task<bool>>? confirmClearHistory = null,
        Func<HistorySessionViewModel, Task<bool>>? confirmRevertSession = null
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
        LastUndoResults.CollectionChanged += (_, _) =>
            OnPropertyChanged(nameof(HasUndoResults));
    }

    partial void OnIsEmptyChanged(bool value)
    {
        HasHistory = !value;
    }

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
                IsEmpty = true;
                StatusMessage = "No rename history found.";
                SelectedSession = null;
                return;
            }

            var sessions = GroupIntoSessions(journal);
            foreach (var session in sessions)
            {
                Sessions.Add(session);
            }

            IsEmpty = false;
            StatusMessage = $"{Sessions.Count} session(s), {journal.Count} total operation(s)";
            SelectedSession = Sessions.FirstOrDefault();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading history: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRevertSelected))]
    private async Task RevertSelectedAsync()
    {
        if (SelectedSession is null) return;
        if (SelectedSession.SessionId == Guid.Empty)
        {
            StatusMessage = "This legacy history session has no stable identity and cannot be safely reverted.";
            return;
        }

        if (!await _confirmRevertSession(SelectedSession)) return;

        try
        {
            var result = await _undoService.UndoSessionAsync(SelectedSession.SessionId);
            LastUndoResults.Clear();
            foreach (var entry in result.Entries)
            {
                LastUndoResults.Add(
                    $"{Path.GetFileName(entry.NewPath)}: {(entry.Success ? "Reverted" : "Not undone")} — {entry.Reason}");
            }

            var revertSummary = result.NotUndoneCount == 0
                ? $"Reverted {result.SucceededCount} operation(s)."
                : $"Reverted {result.SucceededCount} operation(s); {result.NotUndoneCount} not undone.";

            await LoadHistoryAsync();
            StatusMessage = revertSummary;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Revert error: {ex.Message}";
        }
    }

#if !MEDIAMATH_TESTS
    [RelayCommand]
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

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        try
        {
            if (!await _confirmClearHistory()) return;

            await _undoService.ClearAsync();

            Sessions.Clear();
            SelectedSession = null;
            LastUndoResults.Clear();
            IsEmpty = true;
            StatusMessage = "History cleared.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Clear error: {ex.Message}";
        }
    }

#if !MEDIAMATH_TESTS
    private async Task<bool> ConfirmClearHistoryAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "Clear History",
            Content = "This removes history records only. It will not undo, move, copy, delete, or otherwise change any files. This action cannot be undone.",
            PrimaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        return await GetDialogService().ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmRevertSessionAsync(HistorySessionViewModel session)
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
#else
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
