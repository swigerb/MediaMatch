using System.Text.RegularExpressions;

namespace MediaMatch.Infrastructure.Http;

/// <summary>Removes credentials from values that are safe to write to logs or output.</summary>
public static partial class SensitiveDataRedactor
{
    [GeneratedRegex(
        @"(?<prefix>[""']?(?i:api[_-]?key|token|password|secret|authorization|pin)[""']?\s*[=:]\s*)(?<quote>[""'])(?<value>.*?)(\k<quote>)",
        RegexOptions.CultureInvariant)]
    private static partial Regex QuotedSensitiveAssignment();

    [GeneratedRegex(
        @"(?<prefix>[""']?(?i:api[_-]?key|token|password|secret|authorization|pin)[""']?\s*[=:]\s*)(?:(?i:bearer|basic)\s+)?(?<value>[^&,\s}]+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex BareSensitiveAssignment();

    /// <summary>Returns a URL with all query and fragment values removed.</summary>
    public static string RedactUrl(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var absoluteUri))
            return absoluteUri.GetLeftPart(UriPartial.Path);

        var queryIndex = value.IndexOfAny(['?', '#']);
        return queryIndex >= 0 ? value[..queryIndex] : value;
    }

    /// <summary>Masks assignments commonly used for provider credentials.</summary>
    public static string RedactText(string value)
    {
        var quoted = QuotedSensitiveAssignment().Replace(value, match =>
            string.Concat(
                match.Groups["prefix"].Value,
                match.Groups["quote"].Value,
                "****",
                match.Groups["quote"].Value));
        return BareSensitiveAssignment().Replace(quoted, match =>
            string.Concat(match.Groups["prefix"].Value, "****"));
    }
}
