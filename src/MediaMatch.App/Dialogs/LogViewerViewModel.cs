using System.Collections.ObjectModel;
using MediaMatch.App.ViewModels;
using Serilog.Events;

namespace MediaMatch.App.Dialogs;

public enum LogViewerDataset
{
    Logs,
    Traces
}

public sealed class LogViewerViewModel
{
    private readonly ObservableCollection<LogEntryViewModel> _allLogs = [];
    private readonly ObservableCollection<TraceEntryViewModel> _allTraces = [];
    private readonly Dictionary<LogViewerDataset, string> _searches = new()
    {
        [LogViewerDataset.Logs] = string.Empty,
        [LogViewerDataset.Traces] = string.Empty
    };

    public LogViewerViewModel()
    {
        LogEntries = [];
        TraceEntries = [];
    }

    public ObservableCollection<LogEntryViewModel> LogEntries { get; }
    public ObservableCollection<TraceEntryViewModel> TraceEntries { get; }
    public LogViewerDataset SelectedDataset { get; private set; } = LogViewerDataset.Logs;
    public LogEventLevel? LogLevelFilter { get; private set; }
    public string SearchText => _searches[SelectedDataset];
    public bool IsTraceDataset => SelectedDataset == LogViewerDataset.Traces;
    public string SearchPlaceholder => IsTraceDataset
        ? UiText.Get("ReviewSearchTracesPlaceholder")
        : UiText.Get("ReviewSearchLogsPlaceholder");
    public string SearchAutomationName => IsTraceDataset ? UiText.Get("ReviewSearchTraces") : UiText.Get("ReviewSearchLogs");
    public string ClearButtonText => IsTraceDataset ? UiText.Get("ReviewClearTraces") : UiText.Get("ReviewClearLogs");
    public string? LastExportedPath { get; private set; }
    public bool CanOpenExportedFile => LastExportedPath is not null;
    public string EmptyTraceMessage => !IsTraceDataset || TraceEntries.Count > 0
        ? string.Empty
        : _allTraces.Count == 0 ? UiText.Get("ReviewNoTraces") : UiText.Get("ReviewNoMatchingTraces");
    public string FooterText => IsTraceDataset
        ? UiText.Format("ReviewTraceCount", TraceEntries.Count, _allTraces.Count)
        : UiText.Format("ReviewLogCount", LogEntries.Count, _allLogs.Count);
    public IReadOnlyList<LogEntryViewModel> AllLogs => _allLogs;
    public IReadOnlyList<TraceEntryViewModel> AllTraces => _allTraces;

    public void SelectDataset(LogViewerDataset dataset)
    {
        SelectedDataset = dataset;
    }

    public void SetSearchText(string? searchText)
    {
        _searches[SelectedDataset] = searchText?.Trim() ?? string.Empty;
        ApplyActiveFilter();
    }

    public void SetLogLevelFilter(LogEventLevel? level)
    {
        LogLevelFilter = level;
        if (!IsTraceDataset)
            ApplyActiveFilter();
    }

    public void LoadLogs(IEnumerable<LogEntryViewModel> logs)
    {
        ArgumentNullException.ThrowIfNull(logs);
        Replace(_allLogs, logs);
        ApplyLogFilter();
    }

    public void AddTrace(TraceEntryViewModel trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        _allTraces.Insert(0, trace);
        ApplyTraceFilter();
    }

    public void ClearTraces()
    {
        _allTraces.Clear();
        TraceEntries.Clear();
    }

    public void ClearLogs()
    {
        _allLogs.Clear();
        LogEntries.Clear();
    }

    public void ClearSelected()
    {
        if (IsTraceDataset)
            ClearTraces();
        else
            ClearLogs();
    }

    public async Task<DiagnosticsExportResult> ExportAsync(
        IDiagnosticsExportTarget target,
        DiagnosticsSystemInfo systemInfo,
        DateTimeOffset? generatedAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(systemInfo);
        LastExportedPath = null;

        try
        {
            var path = await target.PickSavePathAsync(cancellationToken);
            if (path is null)
                return DiagnosticsExportResult.Cancelled();
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("The export destination path is empty.");

            var content = DiagnosticsExportFormatter.Format(
                generatedAt ?? DateTimeOffset.Now,
                systemInfo,
                _allLogs,
                _allTraces);
            await target.WriteAllTextAsync(path, content, cancellationToken);
            LastExportedPath = path;
            return DiagnosticsExportResult.Succeeded(path);
        }
        catch (OperationCanceledException ex)
        {
            return DiagnosticsExportResult.Cancelled(ex);
        }
        catch (Exception ex)
        {
            return DiagnosticsExportResult.Failed(ex);
        }
    }

    private void ApplyActiveFilter()
    {
        if (IsTraceDataset)
            ApplyTraceFilter();
        else
            ApplyLogFilter();
    }

    private void ApplyLogFilter()
    {
        LogEntries.Clear();
        var search = _searches[LogViewerDataset.Logs];
        foreach (var entry in _allLogs)
        {
            if (LogLevelFilter.HasValue && entry.RawLevel != LogLevelFilter)
                continue;
            if (!string.IsNullOrEmpty(search) &&
                !entry.Message.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;

            LogEntries.Add(entry);
        }
    }

    private void ApplyTraceFilter()
    {
        TraceEntries.Clear();
        var search = _searches[LogViewerDataset.Traces];
        foreach (var entry in _allTraces)
        {
            if (!string.IsNullOrEmpty(search) &&
                !entry.AutomationName.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;

            TraceEntries.Add(entry);
        }
    }

    private static void Replace<T>(ObservableCollection<T> destination, IEnumerable<T> source)
    {
        destination.Clear();
        foreach (var item in source)
            destination.Add(item);
    }
}

public sealed record DiagnosticsSystemInfo(
    string AppVersion,
    string OperatingSystem,
    string Framework,
    string ProcessArchitecture,
    string OsArchitecture,
    string Culture)
{
    public static DiagnosticsSystemInfo Create() => new(
        AppVersionFormatter.GetInformationalVersion(typeof(LogViewerViewModel).Assembly),
        System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
        System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
        System.Globalization.CultureInfo.CurrentCulture.Name);
}

public enum DiagnosticsExportStatus
{
    Succeeded,
    Cancelled,
    Failed
}

public sealed record DiagnosticsExportResult
{
    private DiagnosticsExportResult(
        DiagnosticsExportStatus status,
        string? path,
        Exception? exception)
    {
        Status = status;
        Path = path;
        Exception = exception;
    }

    public DiagnosticsExportStatus Status { get; }
    public string? Path { get; }
    public Exception? Exception { get; }

    public static DiagnosticsExportResult Succeeded(string path) =>
        new(DiagnosticsExportStatus.Succeeded, path, null);

    public static DiagnosticsExportResult Cancelled(Exception? exception = null) =>
        new(DiagnosticsExportStatus.Cancelled, null, exception);

    public static DiagnosticsExportResult Failed(Exception exception) =>
        new(DiagnosticsExportStatus.Failed, null, exception);
}

public interface IDiagnosticsExportTarget
{
    Task<string?> PickSavePathAsync(CancellationToken cancellationToken = default);
    Task WriteAllTextAsync(
        string path,
        string content,
        CancellationToken cancellationToken = default);
}
