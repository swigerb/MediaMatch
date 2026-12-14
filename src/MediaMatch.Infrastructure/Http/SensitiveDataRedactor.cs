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

    [GeneratedRegex(
        @"https?://[^\s""'<>]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AbsoluteHttpUrl();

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
        var urlsRemoved = AbsoluteHttpUrl().Replace(value, match => RedactUrl(match.Value));
        var quoted = QuotedSensitiveAssignment().Replace(urlsRemoved, match =>
            string.Concat(
                match.Groups["prefix"].Value,
                match.Groups["quote"].Value,
                "****",
                match.Groups["quote"].Value));
        return BareSensitiveAssignment().Replace(quoted, match =>
            string.Concat(match.Groups["prefix"].Value, "****"));
    }

    /// <summary>Copies an exception graph with credential-bearing messages removed.</summary>
    public static Exception RedactException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var inner = exception.InnerException is null
            ? null
            : RedactException(exception.InnerException);
        var message = RedactText(exception.Message);
        return exception is HttpRequestException httpRequestException
            ? new HttpRequestException(message, inner, httpRequestException.StatusCode)
            : new Exception(message, inner);
    }
}
