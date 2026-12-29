using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Infrastructure.Providers;

internal static partial class AnimeMetadataSupport
{
    public static string ResolveTitle(
        AppSettings settings,
        string? english,
        string? romaji,
        string? native)
    {
        var values = settings.AnimeTitleLanguage == AnimeTitleLanguage.Romaji
            ? new[] { romaji, english, native }
            : new[] { english, romaji, native };
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim()
            ?? string.Empty;
    }

    public static string? PlainText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        // Only tags that start a new line leave a space: "<i>Title</i>, a show" has none before the comma.
        var decoded = WebUtility.HtmlDecode(Tag().Replace(
            value, match => match.Groups[1].Success ? " " : string.Empty));
        return string.Join(
            ' ',
            decoded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static int GetSeason(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return 1;

        var match = Season().Match(title);
        if (match.Success &&
            int.TryParse(
                match.Groups["number"].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var season) &&
            season > 0)
        {
            return season;
        }

        var ordinal = OrdinalSeason().Match(title);
        if (ordinal.Success)
        {
            return int.Parse(
                ordinal.Groups["number"].Value,
                CultureInfo.InvariantCulture);
        }

        var part = PartSeason().Match(title);
        return part.Success &&
            int.TryParse(
                part.Groups["number"].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var partNumber) &&
            partNumber > 0
                ? partNumber
                : 1;
    }

    public static string? StripSeason(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var stripped = SeasonMarker().Replace(title, " ");
        stripped = SeparatorSpacing().Replace(stripped, NormalizeSeparator);
        stripped = LeadingSeparator().Replace(stripped, string.Empty);
        stripped = TrailingSeparator().Replace(stripped, string.Empty);
        stripped = Whitespace().Replace(stripped, " ").Trim();
        return string.IsNullOrWhiteSpace(stripped) ? null : stripped;
    }

    public static IReadOnlyList<string> Aliases(params string?[] values) =>
        values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string NormalizeSeparator(Match match)
    {
        var separator = match.Groups["separator"].Value;
        var hasLeadingSpace = match.Groups["leading"].Length > 0;
        var hasTrailingSpace = match.Groups["trailing"].Length > 0;
        return (hasLeadingSpace, hasTrailingSpace) switch
        {
            (true, false) => $" {separator}",
            (false, true) => $"{separator} ",
            (true, true) => $" {separator} ",
            _ => separator
        };
    }

    [GeneratedRegex(@"</?(?:(p|br|div|li)\b|[a-z])[^<>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    [GeneratedRegex(
        @"\bSeason\s+(?<number>\d{1,2})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex Season();

    [GeneratedRegex(
        @"\b(?<number>\d{1,2})(?:st|nd|rd|th)\s+Season\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex OrdinalSeason();

    [GeneratedRegex(
        @"\bPart\s+(?<number>\d{1,2})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PartSeason();

    [GeneratedRegex(
        @"(?:\bSeason\s+\d{1,2}\b|\b\d{1,2}(?:st|nd|rd|th)\s+Season\b|\bPart\s+\d{1,2}\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SeasonMarker();

    [GeneratedRegex(
        @"(?<leading>\s*)(?<separator>[-–—:])(?<trailing>\s*)",
        RegexOptions.Compiled)]
    private static partial Regex SeparatorSpacing();

    [GeneratedRegex(@"^\s*(?:[-–—:]\s*)+", RegexOptions.Compiled)]
    private static partial Regex LeadingSeparator();

    [GeneratedRegex(@"(?:\s*[-–—:])+\s*$", RegexOptions.Compiled)]
    private static partial Regex TrailingSeparator();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex Whitespace();
}
