using System.Text;
using System.Text.RegularExpressions;

namespace MediaMatch.App.Dialogs;

public static partial class DiagnosticsExportFormatter
{
    public static string Format(
        DateTimeOffset generatedAt,
        DiagnosticsSystemInfo systemInfo,
        IEnumerable<LogEntryViewModel> logs,
        IEnumerable<TraceEntryViewModel> traces)
    {
        ArgumentNullException.ThrowIfNull(systemInfo);
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentNullException.ThrowIfNull(traces);

        if (string.IsNullOrWhiteSpace(systemInfo.AppVersion))
            throw new ArgumentException("The application version is required.", nameof(systemInfo));

        var logSnapshot = logs.ToList();
        var traceSnapshot = traces.ToList();
        var builder = new StringBuilder()
            .AppendLine("Media Match Diagnostics")
            .Append("Generated (UTC): ").AppendLine(generatedAt.ToUniversalTime().ToString("O"))
            .AppendLine()
            .AppendLine("System")
            .AppendLine("------")
            .Append("Application: ").AppendLine(Sanitize(systemInfo.AppVersion))
            .Append("Operating system: ").AppendLine(Sanitize(systemInfo.OperatingSystem))
            .Append("Framework: ").AppendLine(Sanitize(systemInfo.Framework))
            .Append("Process architecture: ").AppendLine(Sanitize(systemInfo.ProcessArchitecture))
            .Append("OS architecture: ").AppendLine(Sanitize(systemInfo.OsArchitecture))
            .Append("Culture: ").AppendLine(Sanitize(systemInfo.Culture))
            .AppendLine()
            .Append("Logs (").Append(logSnapshot.Count).AppendLine(")")
            .AppendLine("----");

        foreach (var log in logSnapshot)
        {
            builder
                .Append('[').Append(Sanitize(log.Timestamp)).Append("] ")
                .Append('[').Append(log.Level).Append("] ")
                .AppendLine(Sanitize(log.Message));
        }

        builder
            .AppendLine()
            .Append("Traces (").Append(traceSnapshot.Count).AppendLine(")")
            .AppendLine("-------");

        foreach (var trace in traceSnapshot)
        {
            builder
                .Append('[').Append(Sanitize(trace.Timestamp)).Append("] ")
                .Append(Sanitize(trace.OperationName))
                .Append(" (").Append(Sanitize(trace.Duration)).Append(')');
            if (!string.IsNullOrWhiteSpace(trace.Tags))
                builder.Append(" ").Append(Sanitize(trace.Tags));
            builder.AppendLine();
        }

        return builder.ToString();
    }

    public static string RedactCredentials(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var redacted = CredentialAssignmentPattern().Replace(
            value,
            "${prefix}[REDACTED]");
        redacted = BearerOrBasicCredentialPattern().Replace(
            redacted,
            "${prefix}[REDACTED]");
        return UriUserInfoPattern().Replace(redacted, "${prefix}[REDACTED]@");
    }

    private static string Sanitize(string? value) =>
        RedactCredentials(LogViewerAutomation.Collapse(value));

    [GeneratedRegex(
        @"(?<prefix>\b(?:Bearer|Basic)\s+)[A-Za-z0-9._~+/=-]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerOrBasicCredentialPattern();

    [GeneratedRegex(
        @"(?<prefix>\b(?:api[-_ ]?key|access[-_ ]?token|refresh[-_ ]?token|token|authorization|password|passwd|pwd|secret|client[-_ ]?secret|credential|credentials)\b\s*[""']?\s*[:=]\s*)(?:(?:Bearer|Basic)\s+)?(?:""[^""]*""|'[^']*'|[^\s,;&}\]]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialAssignmentPattern();

    [GeneratedRegex(
        @"(?<prefix>\bhttps?://[^/\s:@]+:)[^/\s@]+@",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UriUserInfoPattern();
}
