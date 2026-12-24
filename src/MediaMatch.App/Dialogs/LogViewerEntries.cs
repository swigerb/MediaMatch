using System.Diagnostics;
using MediaMatch.Core.Observability;
using Serilog.Events;

namespace MediaMatch.App.Dialogs;

/// <summary>Semantic badge category; the dialog maps each to theme-dictionary brushes.</summary>
public enum LogLevelBadgeKind
{
    Neutral,
    Attention,
    Caution,
    Critical
}

/// <summary>View model for a single log entry row. Contains no UI types so colors stay theme-driven.</summary>
public sealed class LogEntryViewModel
{
    public string Timestamp { get; init; } = string.Empty;
    public string Level { get; init; } = string.Empty;
    public string SpokenLevel { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public LogEventLevel RawLevel { get; init; }

    public LogLevelBadgeKind BadgeKind => BadgeKindFor(RawLevel);
    public bool IsNeutral => BadgeKind == LogLevelBadgeKind.Neutral;
    public bool IsAttention => BadgeKind == LogLevelBadgeKind.Attention;
    public bool IsCaution => BadgeKind == LogLevelBadgeKind.Caution;
    public bool IsCritical => BadgeKind == LogLevelBadgeKind.Critical;

    public string AutomationName =>
        LogViewerAutomation.JoinParts(SpokenLevel, Timestamp, Message);

    public override string ToString() => AutomationName;

    public static string AbbreviationFor(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => "VRB",
        LogEventLevel.Debug => "DBG",
        LogEventLevel.Information => "INF",
        LogEventLevel.Warning => "WRN",
        LogEventLevel.Error => "ERR",
        LogEventLevel.Fatal => "FTL",
        _ => "???"
    };

    public static string SpokenLevelFor(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => UiText.Get("LogVerbose"),
        LogEventLevel.Debug => UiText.Get("LogDebug"),
        LogEventLevel.Information => UiText.Get("LogInformation"),
        LogEventLevel.Warning => UiText.Get("LogWarning"),
        LogEventLevel.Error => UiText.Get("LogError"),
        LogEventLevel.Fatal => UiText.Get("LogFatal"),
        _ => UiText.Get("LogUnknown")
    };

    public static LogLevelBadgeKind BadgeKindFor(LogEventLevel level) => level switch
    {
        LogEventLevel.Information => LogLevelBadgeKind.Attention,
        LogEventLevel.Warning => LogLevelBadgeKind.Caution,
        LogEventLevel.Error or LogEventLevel.Fatal => LogLevelBadgeKind.Critical,
        _ => LogLevelBadgeKind.Neutral
    };

    public static LogEntryViewModel Create(DateTimeOffset timestamp, LogEventLevel level, string message) => new()
    {
        Timestamp = timestamp.ToString("HH:mm:ss"),
        Level = AbbreviationFor(level),
        SpokenLevel = SpokenLevelFor(level),
        Message = message,
        RawLevel = level
    };

    public static LogEntryViewModel FromLogEvent(LogEvent evt) =>
        Create(evt.Timestamp, evt.Level, evt.RenderMessage());
}

/// <summary>View model for a single trace/activity row.</summary>
public sealed class TraceEntryViewModel
{
    public string Timestamp { get; init; } = string.Empty;
    public string OperationName { get; init; } = string.Empty;
    public string Duration { get; init; } = string.Empty;
    public string Tags { get; init; } = string.Empty;

    public string AutomationName =>
        LogViewerAutomation.JoinParts(OperationName, Duration, Timestamp, Tags);

    public override string ToString() => AutomationName;

    public static TraceEntryViewModel FromActivity(Activity activity) => new()
    {
        Timestamp = activity.StartTimeUtc.ToLocalTime().ToString("HH:mm:ss"),
        OperationName = activity.OperationName,
        Duration = FormatDuration(activity.Duration),
        Tags = MediaMatchTelemetry.FormatTags(activity)
    };

    public static string FormatDuration(TimeSpan duration) =>
        duration.TotalMilliseconds < 1000
            ? $"{duration.TotalMilliseconds:F0}ms"
            : $"{duration.TotalSeconds:F1}s";
}

/// <summary>Builds single-line UIA names for log and trace rows.</summary>
public static class LogViewerAutomation
{
    public static string JoinParts(params string?[] parts) =>
        string.Join(", ", parts
            .Select(Collapse)
            .Where(part => part.Length > 0));

    public static string Collapse(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : string.Join(' ', value.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
