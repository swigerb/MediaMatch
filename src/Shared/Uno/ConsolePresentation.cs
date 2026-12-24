using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Commands;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

#if MEDIAMATCH_UNO_LINUX
namespace MediaMatch.App.Linux.ViewModels;
#elif MEDIAMATCH_UNO_MACOS
namespace MediaMatch.App.macOS.ViewModels;
#else
namespace MediaMatch.App.ViewModels;
#endif

public enum ConsoleEntryKind
{
    Info,
    Success,
    Progress,
    Warning,
    Cancelled,
    Error,
    Diff
}

public sealed record ConsoleEntry
{
    public ConsoleEntry(
        ConsoleEntryKind kind,
        string text,
        string? oldName = null,
        string? newName = null,
        DateTimeOffset? timestamp = null,
        bool isSensitive = false,
        string? severityLabel = null,
        bool copyAsRaw = false,
        int? exitCode = null,
        string? progressKey = null)
    {
        Kind = kind;
        Text = ConsoleTextSanitizer.Sanitize(text, isSensitive);
        OldName = oldName is null
            ? null
            : ConsoleTextSanitizer.Sanitize(oldName, isSensitive);
        NewName = newName is null
            ? null
            : ConsoleTextSanitizer.Sanitize(newName, isSensitive);
        Timestamp = timestamp ?? DateTimeOffset.Now;
        IsSensitive = isSensitive;
        _severityLabel = severityLabel;
        CopyAsRaw = copyAsRaw;
        ExitCode = exitCode;
        ProgressKey = progressKey;
    }

    private readonly string? _severityLabel;

    public ConsoleEntryKind Kind { get; }

    public string Text { get; }

    public string? OldName { get; }

    public string? NewName { get; }

    public DateTimeOffset Timestamp { get; }

    public bool IsSensitive { get; }

    public bool IsInfo => Kind == ConsoleEntryKind.Info;

    public bool IsSuccess => Kind == ConsoleEntryKind.Success;

    public bool IsProgress => Kind == ConsoleEntryKind.Progress;

    public bool IsWarning => Kind == ConsoleEntryKind.Warning;

    public bool IsCancelled => Kind == ConsoleEntryKind.Cancelled;

    public bool IsError => Kind == ConsoleEntryKind.Error;

    public bool IsDiff => Kind == ConsoleEntryKind.Diff;

    public string SeverityIcon => Kind switch
    {
        ConsoleEntryKind.Info => "\uE946",
        ConsoleEntryKind.Success => "\uE73E",
        ConsoleEntryKind.Progress => "\uE895",
        ConsoleEntryKind.Warning => "\uE7BA",
        ConsoleEntryKind.Cancelled => "\uE711",
        ConsoleEntryKind.Error => "\uEA39",
        ConsoleEntryKind.Diff => "\uE8AB",
        _ => "\uE946"
    };

    public bool CopyAsRaw { get; }

    public int? ExitCode { get; }

    public string? ProgressKey { get; }

    public string SeverityLabel => _severityLabel ??
        Kind switch
        {
            ConsoleEntryKind.Info => "INFO",
            ConsoleEntryKind.Success => "OK",
            ConsoleEntryKind.Progress => "PROGRESS",
            ConsoleEntryKind.Warning => "WARNING",
            ConsoleEntryKind.Cancelled => "CANCELLED",
            ConsoleEntryKind.Error => "ERROR",
            ConsoleEntryKind.Diff => "RENAME",
            _ => "INFO"
        };

    public string TimestampText => Timestamp.ToLocalTime().ToString("HH:mm:ss");

    public string DisplayText => IsDiff
        ? $"{OldName ?? string.Empty} -> {NewName ?? string.Empty}"
        : Text;

    public string AccessibilityText =>
        $"{SeverityLabel}: {DisplayText}";

    public string ToCopyText()
    {
        var text = ConsoleTextSanitizer.Sanitize(DisplayText, IsSensitive);
        return CopyAsRaw
            ? text
            : $"{TimestampText} [{SeverityLabel}] {text}";
    }

    public static ConsoleEntry Diff(string oldName, string newName, DateTimeOffset? timestamp = null) =>
        new(ConsoleEntryKind.Diff, string.Empty, oldName, newName, timestamp);
}

public interface IConsoleCommandExecutor
{
    IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
        string commandLine,
        CancellationToken cancellationToken = default);
}

public interface IConsoleUiDispatcher
{
    Task InvokeAsync(Action action, CancellationToken cancellationToken = default);
}

public interface IConsoleClipboard
{
    Task SetTextAsync(string text);
}

public sealed partial class ConsoleViewModel : ViewModelBase
{
    public const int DefaultOutputRetention = 1_000;
    public const int DefaultHistoryRetention = 100;
    public static readonly TimeSpan DefaultOutputFlushInterval =
        TimeSpan.FromMilliseconds(75);

    private readonly int _outputRetention;
    private readonly int _historyRetention;
    private readonly TimeSpan _outputFlushInterval;
    private readonly IConsoleUiDispatcher _dispatcher;
    private readonly IConsoleClipboard _clipboard;
    private readonly ILogger<ConsoleViewModel> _logger;
    private readonly List<string> _history = [];
    private IConsoleCommandExecutor _executor;
    private CancellationTokenSource? _executionCancellation;
    private bool _isApplyingHistory;
    private bool _acceptsCancellation;
    private int _historyIndex;
    private string _historyDraft = string.Empty;

    public ConsoleViewModel(
        IConsoleCommandExecutor? executor = null,
        IConsoleUiDispatcher? dispatcher = null,
        IConsoleClipboard? clipboard = null,
        int outputRetention = DefaultOutputRetention,
        int historyRetention = DefaultHistoryRetention,
        TimeSpan? outputFlushInterval = null,
        ILogger<ConsoleViewModel>? logger = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(outputRetention, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyRetention, 1);
        var flushInterval = outputFlushInterval ?? DefaultOutputFlushInterval;
        if (flushInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(
                nameof(outputFlushInterval),
                "The console output flush interval must be positive.");

        _executor = executor ?? UnavailableConsoleCommandExecutor.Instance;
        _dispatcher = dispatcher ?? ImmediateConsoleUiDispatcher.Instance;
        _clipboard = clipboard ?? UnavailableConsoleClipboard.Instance;
        _logger = logger ?? NullLogger<ConsoleViewModel>.Instance;
        _outputRetention = outputRetention;
        _historyRetention = historyRetention;
        _outputFlushInterval = flushInterval;
        _historyIndex = 0;
    }

    public ObservableCollection<ConsoleEntry> Entries { get; } = [];

    public IReadOnlyList<string> History => _history;

    [ObservableProperty]
    public partial string InputText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    private string _statusText = Text("ConsoleReady", "Ready");

    public string StatusText
    {
        get => _statusText;
        set => SetStatus(value);
    }

    [ObservableProperty]
    public partial string LiveRegionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int DiscardedEntryCount { get; set; }

    public bool HasDiscardedEntries => DiscardedEntryCount > 0;

    public bool CanExecuteCommand => !IsBusy && !string.IsNullOrWhiteSpace(InputText);

    public bool CanCancelCommand => IsBusy;

    public bool IsStatusError { get; private set; }

    public string StatusAccessibilityName => IsStatusError
        ? Text("ConsoleErrorStatus", "Command status error: {0}", StatusText)
        : Text("ConsoleStatus", "Command status: {0}", StatusText);

    public string ToggleVisibilityAccessibilityName =>
        IsExpanded ? Text("ConsoleHide", "Hide command console") : Text("ConsoleShow", "Show command console");

    public string ToggleVisibilityGlyph =>
        IsExpanded ? "\uE70D" : "\uE70E";

    public string RetentionStatus =>
        HasDiscardedEntries
            ? Text("ConsoleDiscarded", "{0} entries shown; {1} older entries discarded.", Entries.Count, DiscardedEntryCount)
            : Text("ConsoleEntries", "{0} entries shown.", Entries.Count);

    private static string Text(string key, string english, params object?[] args) =>
        ConsoleInteractionPresentation.Text(key, english, args);

    public void SetExecutor(IConsoleCommandExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);
        _executor = executor;
    }

    partial void OnInputTextChanged(string value)
    {
        if (!_isApplyingHistory)
            ResetHistoryNavigation();
        ExecuteCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        ExecuteCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ToggleVisibilityAccessibilityName));
        OnPropertyChanged(nameof(ToggleVisibilityGlyph));
    }

    private void SetStatus(string text, bool isError = false)
    {
        if (_statusText == text && IsStatusError == isError)
            return;

        IsStatusError = isError;
        SetProperty(ref _statusText, text, nameof(StatusText));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(StatusAccessibilityName));
    }

    partial void OnDiscardedEntryCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasDiscardedEntries));
        OnPropertyChanged(nameof(RetentionStatus));
    }

    public bool NavigateHistoryPrevious()
    {
        if (_history.Count == 0)
            return false;

        if (_historyIndex == _history.Count)
            _historyDraft = InputText;

        if (_historyIndex <= 0)
            return false;

        _historyIndex--;
        SetHistoryInput(_history[_historyIndex]);
        return true;
    }

    public bool NavigateHistoryNext()
    {
        if (_historyIndex >= _history.Count)
            return false;

        _historyIndex++;
        SetHistoryInput(_historyIndex == _history.Count
            ? _historyDraft
            : _history[_historyIndex]);
        return true;
    }

    public void ResetHistoryNavigation()
    {
        _historyIndex = _history.Count;
        _historyDraft = InputText;
    }

    public string BuildCopyText() =>
        string.Join(Environment.NewLine, Entries.Select(entry => entry.ToCopyText()));

    [RelayCommand(CanExecute = nameof(CanExecuteCommand))]
    public async Task ExecuteAsync()
    {
        if (IsBusy)
            return;

        var commandLine = InputText.Trim();
        if (commandLine.Length == 0)
            return;

        RecordHistory(commandLine);
        IsBusy = true;
        // The editor belongs to the next command as soon as this submission is accepted.
        InputText = string.Empty;
        LiveRegionText = string.Empty;
        StatusText = Text("ConsoleRunning", "Running");
        var batch = new List<ConsoleEntry>(32);
        var completion = new ConsoleCompletion();
        using var cancellation = new CancellationTokenSource();
        _executionCancellation = cancellation;
        _acceptsCancellation = true;

        try
        {
            batch.Add(new ConsoleEntry(ConsoleEntryKind.Info, $"> {commandLine}"));

            await Task.Run(() =>
                StreamEntriesAsync(batch, commandLine, completion, cancellation.Token));

            _acceptsCancellation = false;
            ApplyCompletionStatus(completion.ExitCode ?? MediaMatchExitCodes.Success);
        }
        catch (OperationCanceledException)
        {
            var canceledEntries = new List<ConsoleEntry>(batch)
            {
                new(ConsoleEntryKind.Cancelled, "Command cancelled."),
                new(
                    ConsoleEntryKind.Cancelled,
                    $"Exit code: {MediaMatchExitCodes.Cancelled}.",
                    exitCode: MediaMatchExitCodes.Cancelled)
            };
            await AppendBatchAsync(
                canceledEntries,
                CancellationToken.None);
            StatusText = Text("ConsoleCancelled", "Cancelled (exit 130)");
            LiveRegionText = Text("ConsoleCancelAnnouncement", "Command cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Console command execution failed");
            var failedEntries = new List<ConsoleEntry>(batch)
            {
                new(
                    ConsoleEntryKind.Error,
                    "Command failed. See MediaMatch diagnostics for details."),
                new(
                    ConsoleEntryKind.Error,
                    $"Exit code: {MediaMatchExitCodes.OperationalFailure}.",
                    exitCode: MediaMatchExitCodes.OperationalFailure)
            };
            await AppendBatchAsync(
                failedEntries,
                CancellationToken.None);
            SetStatus(Text("ConsoleFailed", "Failed (exit {0})", MediaMatchExitCodes.OperationalFailure), isError: true);
            LiveRegionText = Text("ConsoleFailureAnnouncement", "Command failed. See MediaMatch diagnostics for details.");
        }
        finally
        {
            _acceptsCancellation = false;
            _executionCancellation = null;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelCommand))]
    public void Cancel()
    {
        if (!_acceptsCancellation)
            return;

        StatusText = Text("ConsoleCancelling", "Canceling");
        _executionCancellation?.Cancel();
    }

    [RelayCommand]
    public void ToggleVisibility() => IsExpanded = !IsExpanded;

    [RelayCommand]
    public void ClearOutput()
    {
        Entries.Clear();
        DiscardedEntryCount = 0;
        StatusText = Text("ConsoleCleared", "Output cleared");
        // Clearing is silent to avoid an unnecessary announcement; the empty value resets
        // dedupe so an identical later terminal or copy outcome is still announced.
        LiveRegionText = string.Empty;
        OnPropertyChanged(nameof(RetentionStatus));
    }

    [RelayCommand]
    public async Task CopyOutputAsync()
    {
        try
        {
            await _clipboard.SetTextAsync(BuildCopyText());
            AnnounceCopyOutcome(Entries.Count == 0
                ? Text("ConsoleNoOutput", "No output to copy")
                : Text("ConsoleCopied", "Output copied"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Console copy failed");
            AnnounceCopyOutcome(Text("ConsoleCopyFailed", "Copy failed"), isError: true);
        }
    }

    public void Dispose()
    {
        _acceptsCancellation = false;
        _executionCancellation?.Cancel();
    }

    private void AnnounceCopyOutcome(string outcome, bool isError = false)
    {
        SetStatus(outcome, isError);
        LiveRegionText = string.Empty;
        LiveRegionText = outcome;
    }

    private async Task StreamEntriesAsync(
        List<ConsoleEntry> batch,
        string commandLine,
        ConsoleCompletion completion,
        CancellationToken cancellationToken)
    {
        await AppendAndClearBatchAsync(batch, cancellationToken);

        var enumerator = _executor
            .ExecuteAsync(commandLine, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        Task<bool>? moveNextTask = null;
        Task? flushTask = null;
        CancellationTokenSource? flushCancellation = null;
        var bodyFailed = false;

        try
        {
            moveNextTask = enumerator.MoveNextAsync().AsTask();
            while (true)
            {
                var completedTask = await SelectNextWorkAsync(moveNextTask, flushTask);

                if (ReferenceEquals(completedTask, moveNextTask))
                {
                    if (!await moveNextTask)
                        break;

                    var entry = enumerator.Current;
                    AddToBatch(batch, entry);
                    if (entry.ExitCode.HasValue)
                        completion.ExitCode = entry.ExitCode;
                    moveNextTask = enumerator.MoveNextAsync().AsTask();

                    if (batch.Count >= 32 || IsAttentionEntry(entry))
                    {
                        StopFlushTimer();
                        await AppendAndClearBatchAsync(batch, cancellationToken);
                    }
                    else if (flushTask is null)
                    {
                        flushCancellation =
                            CancellationTokenSource.CreateLinkedTokenSource(
                                cancellationToken);
                        flushTask = Task.Delay(
                            _outputFlushInterval,
                            flushCancellation.Token);
                    }
                }
                else
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    StopFlushTimer();
                    await AppendAndClearBatchAsync(batch, cancellationToken);
                }
            }

            StopFlushTimer();
            await AppendAndClearBatchAsync(batch, CancellationToken.None);
        }
        catch
        {
            bodyFailed = true;
            throw;
        }
        finally
        {
            StopFlushTimer();
            if (moveNextTask is not null)
            {
                try
                {
                    await moveNextTask.ConfigureAwait(false);
                }
                catch when (bodyFailed)
                {
                    // Preserve the original stream/dispatcher failure while observing
                    // the outstanding move required before enumerator disposal.
                }
            }

            try
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
            catch when (bodyFailed)
            {
                // Dispose cannot replace the original cancellation or stream failure.
            }
        }

        void StopFlushTimer()
        {
            flushCancellation?.Cancel();
            flushCancellation?.Dispose();
            flushCancellation = null;
            flushTask = null;
        }
    }

    private async Task AppendAndClearBatchAsync(
        List<ConsoleEntry> batch,
        CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
            return;

        await AppendBatchAsync(batch, cancellationToken);
        batch.Clear();
    }

    private async Task AppendBatchAsync(
        IReadOnlyCollection<ConsoleEntry> batch,
        CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
            return;

        var preDispatchDiscardCount = 0;
        IReadOnlyCollection<ConsoleEntry> retained = batch;
        if (batch.Count > _outputRetention)
        {
            preDispatchDiscardCount = batch.Count - _outputRetention;
            retained = batch
                .Skip(preDispatchDiscardCount)
                .ToArray();
        }

        await _dispatcher.InvokeAsync(
            () => AppendEntriesOnUiThread(retained, preDispatchDiscardCount),
            cancellationToken);
    }

    private void AppendEntriesOnUiThread(
        IReadOnlyCollection<ConsoleEntry> entries,
        int preDispatchDiscardCount = 0)
    {
        var excess = Math.Max(0, Entries.Count + entries.Count - _outputRetention);
        var existingDiscardCount = Math.Min(excess, Entries.Count);
        for (var index = 0; index < existingDiscardCount; index++)
            Entries.RemoveAt(0);

        foreach (var entry in entries)
            Entries.Add(entry);

        var discardedCount = preDispatchDiscardCount + existingDiscardCount;
        if (discardedCount > 0)
            DiscardedEntryCount += discardedCount;
        OnPropertyChanged(nameof(RetentionStatus));
    }

    private static void AddToBatch(
        List<ConsoleEntry> batch,
        ConsoleEntry entry)
    {
        if (entry.Kind == ConsoleEntryKind.Progress &&
            !string.IsNullOrWhiteSpace(entry.ProgressKey))
        {
            for (var index = batch.Count - 1; index >= 0; index--)
            {
                if (batch[index].Kind == ConsoleEntryKind.Progress &&
                    string.Equals(
                        batch[index].ProgressKey,
                        entry.ProgressKey,
                        StringComparison.Ordinal))
                {
                    batch.RemoveAt(index);
                    break;
                }
            }
        }

        batch.Add(entry);
    }

    private static bool IsAttentionEntry(ConsoleEntry entry) =>
        entry.Kind is
            ConsoleEntryKind.Warning or
            ConsoleEntryKind.Cancelled or
            ConsoleEntryKind.Error;

    internal static async Task<Task> SelectNextWorkAsync(
        Task<bool> moveNextTask,
        Task? flushTask)
    {
        if (flushTask?.IsCompleted == true)
            return flushTask;

        return flushTask is null
            ? await Task.WhenAny(moveNextTask)
            : await Task.WhenAny(moveNextTask, flushTask);
    }

    private void ApplyCompletionStatus(int exitCode)
    {
        var status = exitCode switch
        {
            MediaMatchExitCodes.Success => Text("ConsoleCompleted", "Completed (exit 0)"),
            MediaMatchExitCodes.UsageOrConfiguration => Text("ConsoleUsage", "Usage error (exit 2)"),
            MediaMatchExitCodes.Cancelled => Text("ConsoleCancelled", "Cancelled (exit 130)"),
            _ => Text("ConsoleFailed", "Failed (exit {0})", exitCode)
        };
        SetStatus(status, exitCode is not (MediaMatchExitCodes.Success or MediaMatchExitCodes.Cancelled));
        LiveRegionText = Text("ConsoleExitAnnouncement", "Command completed with exit code {0}. {1}", exitCode, RetentionStatus);
    }

    private void RecordHistory(string commandLine)
    {
        var historyValue = ConsoleTextSanitizer.Sanitize(commandLine);
        if (_history.Count > 0 &&
            string.Equals(_history[^1], historyValue, StringComparison.Ordinal))
        {
            return;
        }

        _history.Add(historyValue);
        while (_history.Count > _historyRetention)
            _history.RemoveAt(0);
    }

    private void SetHistoryInput(string value)
    {
        _isApplyingHistory = true;
        try
        {
            InputText = value;
        }
        finally
        {
            _isApplyingHistory = false;
        }
    }

    private sealed class UnavailableConsoleCommandExecutor : IConsoleCommandExecutor
    {
        public static UnavailableConsoleCommandExecutor Instance { get; } = new();

        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ConsoleEntry(
                ConsoleEntryKind.Error,
                "Command execution is not connected. Open a supported MediaMatch command host to continue.",
                exitCode: MediaMatchExitCodes.OperationalFailure);
        }

    }

    private sealed class ConsoleCompletion
    {
        public int? ExitCode { get; set; }
    }

    private sealed class ImmediateConsoleUiDispatcher : IConsoleUiDispatcher
    {
        public static ImmediateConsoleUiDispatcher Instance { get; } = new();

        public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class UnavailableConsoleClipboard : IConsoleClipboard
    {
        public static UnavailableConsoleClipboard Instance { get; } = new();

        public Task SetTextAsync(string text) =>
            throw new InvalidOperationException("Clipboard integration is unavailable.");
    }
}

public static partial class ConsoleTextSanitizer
{
    // JSON credentials require a quoted key so prose such as "unavailable token: ..." is not treated as JSON.
    [GeneratedRegex(
        @"(?im)(""(?:[\w.-]*(?:api[_-]?key|token|password|secret)[\w.-]*)""\s*:\s*)(""[^""]*""|'[^']*'|[^\s,}\]]+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex JsonCredentialPattern();

    [GeneratedRegex(
        @"(?im)(?<![\w-])(--?(?:api-?key|token|password|secret))(\s*(?:=|:)\s*|\s+)(?:""[^""]*""|'[^']*'|\S+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex CredentialOptionPattern();

    [GeneratedRegex(
        @"(?im)(\b[\w.-]*(?:api[_-]?key|token|password|secret)[\w.-]*\b)(\s*(?:=|:)\s*)(?!(?:<|\\u003C)input(?:>|\\u003E)\(\d+,\d+\)(?:\s*:\s*error\b|\s*$))(?:""[^""]*""|'[^']*'|\S+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex CredentialAssignmentPattern();

    [GeneratedRegex(
        @"(?im)(\bconfig(?:uration)?\s+set\s+\S*(?:api-?key|token|password|secret)\S*)\s+(?:""[^""]*""|'[^']*'|\S+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex CredentialSetPattern();

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiPattern();

    public static string Sanitize(string text, bool isSensitive = false)
    {
        if (isSensitive)
            return "[redacted sensitive output]";
        if (string.IsNullOrEmpty(text))
            return text;

        var sanitized = AnsiPattern().Replace(text, string.Empty);
        sanitized = CredentialSetPattern().Replace(sanitized, "$1 <redacted>");
        sanitized = JsonCredentialPattern().Replace(sanitized, "$1\"<redacted>\"");
        sanitized = CredentialOptionPattern().Replace(sanitized, "$1 <redacted>");
        return CredentialAssignmentPattern().Replace(sanitized, "$1$2<redacted>");
    }
}
