using System.Text.RegularExpressions;
using MediaMatch.Application.Detection;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Matching;

/// <summary>
/// Represents bounded filename and directory hints for an episode lookup.
/// </summary>
public sealed partial record EpisodeIdentityHint(
    string? SeriesTitle,
    int? Season,
    int? EpisodeNumber,
    DateOnly? AirDate,
    bool IsExplicitFilenameIdentity)
{
    /// <summary>Gets whether the hint identifies a specific episode.</summary>
    public bool HasIdentity => AirDate.HasValue ||
        (Season.HasValue && EpisodeNumber.HasValue);

    /// <summary>
    /// Builds episode identity hints without allowing folders to override an
    /// explicit season/episode or date in the filename.
    /// </summary>
    public static EpisodeIdentityHint Parse(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        var fileName = Path.GetFileName(fullPath);
        var parser = new ReleaseInfoParser();
        var releaseInfo = parser.Parse(fileName);
        if (releaseInfo.SeasonEpisode is not null)
        {
            return new EpisodeIdentityHint(
                releaseInfo.CleanTitle,
                releaseInfo.SeasonEpisode.Season,
                releaseInfo.SeasonEpisode.Episode,
                null,
                IsExplicitFilenameIdentity: true);
        }

        var filenameDate = TryParseDateToken(fileName);
        if (filenameDate.HasValue)
        {
            return new EpisodeIdentityHint(
                RemoveDateToken(releaseInfo.CleanTitle, filenameDate.Value),
                null,
                null,
                filenameDate,
                IsExplicitFilenameIdentity: true);
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
            return new EpisodeIdentityHint(releaseInfo.CleanTitle, null, null, null, false);

        var seasonFolder = new DirectoryInfo(directory);
        var season = TryParseSeasonFolder(seasonFolder.Name);
        var fileEpisode = TryParseLeadingEpisode(fileName);
        if (!season.HasValue || !fileEpisode.HasValue)
        {
            return new EpisodeIdentityHint(
                releaseInfo.CleanTitle,
                null,
                null,
                null,
                IsExplicitFilenameIdentity: false);
        }

        var seriesFolder = seasonFolder.Parent;
        return new EpisodeIdentityHint(
            seriesFolder is null ? null : NormalizeSeriesTitle(seriesFolder.Name),
            season,
            fileEpisode,
            null,
            IsExplicitFilenameIdentity: false);
    }

    /// <summary>
    /// Selects a unique episode whose exact date or season/episode identity agrees
    /// with the bounded hint.
    /// </summary>
    public Episode? Match(IReadOnlyList<Episode> episodes)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        if (AirDate.HasValue)
        {
            return SelectUnique(episodes.Where(episode =>
                episode.AirDate is not null &&
                episode.AirDate.Value.ToDateOnly() == AirDate.Value));
        }

        if (Season.HasValue && EpisodeNumber.HasValue)
        {
            return SelectUnique(episodes.Where(episode =>
                episode.Season == Season.Value &&
                episode.EpisodeNumber == EpisodeNumber.Value));
        }

        return null;
    }

    private static Episode? SelectUnique(IEnumerable<Episode> episodes)
    {
        Episode? selected = null;
        foreach (var episode in episodes)
        {
            if (selected is not null)
                return null;

            selected = episode;
        }

        return selected;
    }

    private static DateOnly? TryParseDateToken(string fileName)
    {
        var match = DateTokenRegex().Match(Path.GetFileNameWithoutExtension(fileName));
        if (!match.Success)
            return null;

        return DateOnly.TryParseExact(
            match.Groups[1].Value,
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out var date)
            ? date
            : null;
    }

    private static string RemoveDateToken(string title, DateOnly date)
    {
        var token = date.ToString(
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture);
        var withoutDate = title.Replace(token, string.Empty, StringComparison.Ordinal);
        return NormalizeSeriesTitle(withoutDate);
    }

    private static int? TryParseSeasonFolder(string directoryName)
    {
        var match = SeasonFolderRegex().Match(directoryName);
        return match.Success && int.TryParse(match.Groups[1].Value, out var season)
            ? season
            : null;
    }

    private static int? TryParseLeadingEpisode(string fileName)
    {
        var match = LeadingEpisodeRegex().Match(Path.GetFileNameWithoutExtension(fileName));
        return match.Success && int.TryParse(match.Groups[1].Value, out var episode)
            ? episode
            : null;
    }

    private static string NormalizeSeriesTitle(string value)
    {
        var normalized = value
            .Replace('.', ' ')
            .Replace('_', ' ')
            .Trim(' ', '-', '[', ']');
        return Regex.Replace(normalized, @"\s+", " ");
    }

    [GeneratedRegex(
        @"(?<!\d)(\d{4}-\d{2}-\d{2})(?!\d)",
        RegexOptions.Compiled)]
    private static partial Regex DateTokenRegex();

    [GeneratedRegex(
        @"^(?:season|series)[\s._-]*(\d{1,2})$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SeasonFolderRegex();

    [GeneratedRegex(
        @"^\s*(\d{1,3})\s*$",
        RegexOptions.Compiled)]
    private static partial Regex LeadingEpisodeRegex();
}
