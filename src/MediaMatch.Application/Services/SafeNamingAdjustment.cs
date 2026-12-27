using MediaMatch.Application.Expressions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Informational diagnostic for a metadata value that was rewritten so it is safe in a file name.
/// It never blocks Apply: the CLI prints it verbatim and the desktop shows it as a note.
/// </summary>
public static class SafeNamingAdjustment
{
    private const string Adjusted = " was adjusted for safe file naming: '";
    private const string Became = "' became '";

    /// <summary>Gets every English field name that can start the diagnostic.</summary>
    public static IReadOnlySet<string> FieldNames => ExpressionTokenDisplayNames.All;

    /// <summary>Formats the diagnostic for one adjusted field value.</summary>
    public static string Format(string field, string original, string adjusted) =>
        $"{field}{Adjusted}{original}{Became}{adjusted}'";

    /// <summary>Returns whether <paramref name="message"/> is exactly a safe naming adjustment.</summary>
    public static bool IsAdjustment(string? message) =>
        TryParse(message, out _, out _, out _);

    /// <summary>
    /// Returns the first warning that is not a safe naming adjustment, or null when there is none.
    /// Failures append their reason after any notes, so this is the warning that explains a failure.
    /// </summary>
    public static string? FirstBlockingWarning(IEnumerable<string>? warnings) =>
        warnings?.FirstOrDefault(warning => !IsAdjustment(warning));

    /// <summary>
    /// Parses a diagnostic produced by <see cref="Format"/>. The field must be a known name and
    /// the adjusted value must be the sanitized original, so errors that quote similar text do not match.
    /// </summary>
    public static bool TryParse(
        string? message,
        out string field,
        out string original,
        out string adjusted)
    {
        field = original = adjusted = string.Empty;
        if (message is null || !message.EndsWith('\''))
            return false;

        var marker = message.IndexOf(Adjusted, StringComparison.Ordinal);
        if (marker <= 0 || !FieldNames.Contains(message[..marker]))
            return false;

        var start = marker + Adjusted.Length;
        var last = message.Length - 1;
        // Metadata may contain the separator itself; only the real split sanitizes to the adjusted value.
        for (var end = message.IndexOf(Became, start, StringComparison.Ordinal);
             end >= 0 && end + Became.Length <= last;
             end = message.IndexOf(Became, end + 1, StringComparison.Ordinal))
        {
            var candidate = message[start..end];
            var result = message[(end + Became.Length)..last];
            if (string.Equals(
                    DestinationPathSafety.SanitizeMetadataSegment(candidate),
                    result,
                    StringComparison.Ordinal))
            {
                field = message[..marker];
                original = candidate;
                adjusted = result;
                return true;
            }
        }

        return false;
    }
}
