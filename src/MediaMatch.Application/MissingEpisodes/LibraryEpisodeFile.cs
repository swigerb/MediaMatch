using System.Globalization;
using System.Text.RegularExpressions;
using MediaMatch.Application.Detection;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.MissingEpisodes;

/// <summary>A run of episodes in viewing order. It can cross from one season into the next.</summary>
internal readonly record struct EpisodeSpan(int StartSeason, int StartEpisode, int EndSeason, int EndEpisode)
{
    public static EpisodeSpan Single(int season, int episode) => new(season, episode, season, episode);

    public bool Contains(int season, int episode) =>
        (season, episode).CompareTo((StartSeason, StartEpisode)) >= 0 &&
        (season, episode).CompareTo((EndSeason, EndEpisode)) <= 0;
}

/// <summary>What a video's name and folders say about the episodes it holds.</summary>
/// <param name="Path">The full path.</param>
/// <param name="Title">The show's title, or an empty string when nothing states one.</param>
/// <param name="LibraryTitle">The show folder's title, when the file is in a season folder.</param>
/// <param name="Year">The show's year, when a name states it.</param>
/// <param name="ProviderIds">Service identifiers from folder tags such as <c>{tvdb-81189}</c>.</param>
/// <param name="Spans">The seasons and episodes that the name states.</param>
/// <param name="Absolute">The first and last number when the name has numbers without a season.</param>
/// <param name="AirDate">The air date, for shows that are named by date.</param>
/// <param name="FolderSeason">The season that the folder states.</param>
internal sealed partial record LibraryEpisodeFile(
    string Path,
    string Title,
    string? LibraryTitle,
    int? Year,
    IReadOnlyDictionary<string, string> ProviderIds,
    IReadOnlyList<EpisodeSpan> Spans,
    (int First, int Last)? Absolute,
    SimpleDate? AirDate,
    int? FolderSeason)
{
    private static readonly ReleaseInfoParser Parser = new();

    private static readonly HashSet<string> ExtraFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "extras", "extra", "featurettes", "behind the scenes", "deleted scenes", "interviews",
        "trailers", "trailer", "sample", "samples", "scenes", "shorts", "bonus", "other"
    };

    /// <summary>Gets whether the name identifies at least one episode.</summary>
    public bool HasEpisode => Spans.Count > 0 || Absolute is not null || AirDate is not null;

    /// <summary>Gets whether the file only holds specials.</summary>
    public bool IsSpecial => Spans.Count > 0 && Spans.All(span =>
        span.EndSeason == 0 || span.EndEpisode == 0 && span.StartSeason == span.EndSeason);

    /// <summary>Gets whether the file is a trailer, sample or other extra instead of an episode.</summary>
    public static bool IsExtra(string path) =>
        ExtraNameRegex().IsMatch(System.IO.Path.GetFileNameWithoutExtension(path)) ||
        System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)) is { } folder &&
        ExtraFolders.Contains(folder.Trim());

    public static LibraryEpisodeFile Parse(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var folder = System.IO.Path.GetDirectoryName(path);
        int? folderSeason = null;
        while (folder is not null && ReadSeasonFolder(System.IO.Path.GetFileName(folder)) is { } season)
        {
            folderSeason ??= season;
            folder = System.IO.Path.GetDirectoryName(folder);
        }

        var showFolder = folder is null ? string.Empty : System.IO.Path.GetFileName(folder);
        var folderTitle = showFolder.Length == 0
            ? string.Empty
            : TrailingSeasonRegex().Replace(Parser.CleanTitle(showFolder + ".mkv"), string.Empty);
        var (spans, absolute, airDate, title, year) = ReadName(name, folderSeason, folderTitle);
        if (title.Length == 0)
            title = folderTitle;
        year ??= YearRegex().Matches(showFolder)
            .Where(match => match.Index > 0)
            .Select(match => (int?)int.Parse(match.Value, CultureInfo.InvariantCulture))
            .LastOrDefault();

        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in ProviderTagRegex().Matches(showFolder))
            ids[tag.Groups["provider"].Value.ToLowerInvariant()] = tag.Groups["id"].Value;

        return new LibraryEpisodeFile(
            path,
            title,
            folderSeason is null ? null : folderTitle,
            year,
            ids,
            spans,
            absolute,
            airDate,
            folderSeason);
    }

    private static (IReadOnlyList<EpisodeSpan> Spans, (int, int)? Absolute, SimpleDate? AirDate, string Title, int? Year)
        ReadName(string name, int? folderSeason, string folderTitle)
    {
        var numbered = NumberedRegex().Match(name);
        if (numbered.Success)
        {
            var prefix = name[..numbered.Index];
            return (ReadSpans(numbered), null, null, CleanPrefix(prefix), ReadYear(prefix));
        }

        var parsed = Parser.ParseSeasonEpisode(name + ".mkv");
        var date = DateRegex().Match(name);
        if (parsed is null or { AbsoluteNumber: not null } &&
            date.Success &&
            SimpleDate.TryCreate(
                int.Parse(date.Groups["y"].Value, CultureInfo.InvariantCulture),
                int.Parse(date.Groups["m"].Value, CultureInfo.InvariantCulture),
                int.Parse(date.Groups["d"].Value, CultureInfo.InvariantCulture),
                out var airDate))
        {
            return ([], null, airDate, CleanPrefix(name[..date.Index]), null);
        }

        // Inside a season folder, a leading number is the episode ("Season 2/05 - Title"), unless
        // it is the show's title ("24/Season 1/24 - 05").
        if (folderSeason is { } season &&
            parsed is null or { AbsoluteNumber: not null } &&
            LeadingNumberRegex().Match(name) is { Success: true } leading &&
            leading.Groups[1].Value != folderTitle &&
            parsed?.EndEpisode is null)
        {
            var episode = int.Parse(leading.Groups[1].Value, CultureInfo.InvariantCulture);
            return ([EpisodeSpan.Single(season, episode)], null, null, string.Empty, null);
        }

        if (parsed is null)
        {
            var longNumber = LongAbsoluteRegex().Match(name);
            if (!longNumber.Success)
                return ([], null, null, Parser.CleanTitle(name + ".mkv"), null);

            var number = int.Parse(longNumber.Groups["n"].Value, CultureInfo.InvariantCulture);
            return ([], (number, number), null, CleanPrefix(name[..longNumber.Index]), null);
        }

        var title = Parser.CleanTitle(name + ".mkv");
        var last = Math.Max(parsed.Episode, parsed.EndEpisode ?? parsed.Episode);
        return parsed.AbsoluteNumber is not null
            ? ([], (parsed.Episode, last), null, title, null)
            : ([new EpisodeSpan(parsed.Season, parsed.Episode, parsed.Season, last)], null, null, title, null);
    }

    // One dash spans everything between two episodes; otherwise each episode is listed.
    private static List<EpisodeSpan> ReadSpans(Match match)
    {
        var season = int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture);
        var episode = int.Parse(match.Groups["e"].Value, CultureInfo.InvariantCulture);
        var spans = new List<EpisodeSpan> { EpisodeSpan.Single(season, episode) };
        foreach (Match next in FollowingEpisodeRegex().Matches(match.Groups["rest"].Value))
        {
            if (next.Groups["s"].Success)
                season = int.Parse(next.Groups["s"].Value, CultureInfo.InvariantCulture);
            episode = int.Parse(next.Groups["e"].Value, CultureInfo.InvariantCulture);
            var previous = spans[^1];
            if (next.Groups["dash"].Success &&
                (season, episode).CompareTo((previous.EndSeason, previous.EndEpisode)) > 0)
            {
                spans[^1] = previous with { EndSeason = season, EndEpisode = episode };
            }
            else
            {
                spans.Add(EpisodeSpan.Single(season, episode));
            }
        }

        return spans;
    }

    private static string CleanPrefix(string prefix) =>
        prefix.Trim(' ', '.', '_', '-', '[', '(').Length == 0
            ? string.Empty
            : Parser.CleanTitle(prefix.TrimEnd(' ', '.', '_', '-', '[', '(') + ".mkv");

    private static int? ReadYear(string prefix) =>
        YearRegex().Matches(prefix).LastOrDefault(match => match.Index > 0) is { } year
            ? int.Parse(year.Value, CultureInfo.InvariantCulture)
            : null;

    private static int? ReadSeasonFolder(string folder)
    {
        if (SpecialsFolderRegex().IsMatch(folder))
            return 0;
        var match = SeasonFolderRegex().Match(folder);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    // S01E01, S01E01E02, S01E01-E03, S01E01-03, S01E01+E02, S01E10-S02E01, S2024E05
    [GeneratedRegex(@"(?<![A-Za-z0-9])[Ss](?<s>\d{1,4})[ ._-]*[Ee][Pp]?(?<e>\d{1,4})(?<rest>(?:[ ._]*[-+&]?[ ._]*(?:[Ss]\d{1,4})?[Ee][Pp]?\d{1,4}(?!\d)|[-+&]\d{2,3}(?![\dA-Za-z]))*)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedRegex();

    [GeneratedRegex(@"(?<dash>-)?[ ._+&]*(?:[Ss](?<s>\d{1,4}))?(?:[Ee][Pp]?)?(?<e>\d{1,4})", RegexOptions.CultureInvariant)]
    private static partial Regex FollowingEpisodeRegex();

    [GeneratedRegex(@"(?<!\d)(?<y>(?:19|20)\d{2})[-. _](?<m>\d{2})[-. _](?<d>\d{2})(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex DateRegex();

    [GeneratedRegex(@"^\s*(\d{1,3})(?=$|[\s._-])(?!\s*[xX]\d)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumberRegex();

    // "One Piece - 1043", but not "Title - 2019".
    [GeneratedRegex(@"[\s.]-[\s.](?<n>\d{3}|(?!19|20)\d{4})(?:v\d+)?(?=[\s\[\](.-]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex LongAbsoluteRegex();

    [GeneratedRegex(@"(?<!\d)(?:19|20)\d{2}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"^(?:season|series|staffel|saison|temporada|シーズン|s)[\s._-]*(\d{1,4})(?=$|[\s._(\[-])(?![\s._-]*e\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFolderRegex();

    [GeneratedRegex(@"\s+(?:S|Season\s*)\d{1,2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingSeasonRegex();

    [GeneratedRegex(@"^specials?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecialsFolderRegex();

    [GeneratedRegex(@"[\[{(](?<provider>tvdb|tmdb|tvmaze)(?:id)?[-=](?<id>\d+)[\]})]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProviderTagRegex();

    [GeneratedRegex(@"(?:^|[\s._-])(?:sample|trailer|featurette|deleted|behindthescenes|interview)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraNameRegex();
}
