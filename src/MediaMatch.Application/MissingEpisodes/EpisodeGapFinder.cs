using MediaMatch.Core.Matching;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.MissingEpisodes;

/// <summary>Compares the files of one show with its episode list.</summary>
internal static class EpisodeGapFinder
{
    private const int ShortestSpecialTitle = 5;

    /// <summary>The gaps in one show.</summary>
    /// <param name="Seasons">The seasons with missing episodes.</param>
    /// <param name="UnmatchedFiles">The files that fit no episode.</param>
    /// <param name="MatchedFileCount">The number of files that fit at least one episode.</param>
    internal sealed record Result(
        IReadOnlyList<MissingEpisodesSeason> Seasons,
        IReadOnlyList<string> UnmatchedFiles,
        int MatchedFileCount);

    public static Result Compare(
        IReadOnlyList<Episode> episodes,
        IReadOnlyList<LibraryEpisodeFile> files,
        SortOrder order,
        bool includeSpecials,
        SimpleDate today)
    {
        var list = episodes
            .DistinctBy(episode => (episode.Season, episode.EpisodeNumber))
            .OrderBy(episode => episode.Season)
            .ThenBy(episode => episode.EpisodeNumber)
            .ToArray();
        var regular = list.Where(episode => !IsSpecial(episode)).ToArray();
        var specials = list.Where(IsSpecial).ToArray();
        var byAbsolute = NumberAbsolutely(regular);
        var owned = new HashSet<Episode>(ReferenceEqualityComparer.Instance);
        var unmatched = new List<string>();
        var matched = 0;
        foreach (var file in files)
        {
            var held = FindRegular(file, regular, byAbsolute, order);
            if (held.Count == 0 && includeSpecials)
                held = FindSpecials(file, specials);

            if (held.Count > 0)
            {
                matched++;
                owned.UnionWith(held);
            }
            else if (!file.IsSpecial)
            {
                // Services number specials differently, so a special without a match says
                // nothing about the order of the regular episodes.
                unmatched.Add(file.Path);
            }
        }

        var seasons = regular
            .Concat(includeSpecials ? specials : [])
            .GroupBy(episode => IsSpecial(episode) ? 0 : episode.Season)
            .OrderBy(group => group.Key == 0 ? int.MaxValue : group.Key)
            .Select(group =>
            {
                var season = group.ToArray();
                return new MissingEpisodesSeason(
                    group.Key,
                    !season.Any(owned.Contains),
                    season
                        .Where((episode, index) =>
                            !owned.Contains(episode) && HasAired(season, index, owned, today))
                        .ToArray());
            })
            .Where(season => season.Episodes.Count > 0)
            .ToArray();
        return new Result(seasons, unmatched, matched);
    }

    private static bool IsSpecial(Episode episode) =>
        episode.Season <= 0 || episode.EpisodeNumber <= 0 || episode.Special is not null;

    /// <summary>
    /// An episode counts as aired the day after its date, because the date is the show's local
    /// date. Without a date, only a later episode that has aired or is in the library proves it.
    /// </summary>
    private static bool HasAired(
        Episode[] season,
        int index,
        HashSet<Episode> owned,
        SimpleDate today)
    {
        if (season[index].AirDate is { IsValid: true } date)
            return date.CompareTo(today) < 0;

        return !IsSpecial(season[index]) && season.Skip(index + 1).Any(later =>
            owned.Contains(later) ||
            later.AirDate is { IsValid: true } laterDate && laterDate.CompareTo(today) < 0);
    }

    private static Dictionary<int, Episode> NumberAbsolutely(Episode[] regular)
    {
        // One long season is an absolute list already. Some services state the numbers, and for
        // the others the position in the whole show is the number.
        var isSingleSeason = regular.Select(episode => episode.Season).Distinct().Count() == 1;
        var hasNumbers = regular.Any(episode => episode.AbsoluteNumber > 0);
        var numbered = new Dictionary<int, Episode>();
        for (var index = 0; index < regular.Length; index++)
        {
            var number = isSingleSeason ? regular[index].EpisodeNumber
                : hasNumbers ? regular[index].AbsoluteNumber ?? 0
                : index + 1;
            if (number > 0)
                numbered.TryAdd(number, regular[index]);
        }

        return numbered;
    }

    private static List<Episode> FindRegular(
        LibraryEpisodeFile file,
        Episode[] regular,
        Dictionary<int, Episode> byAbsolute,
        SortOrder order)
    {
        if (file.AirDate is { } airDate)
            return regular.Where(episode => episode.AirDate == airDate).ToList();

        if (file.Absolute is { } absolute)
        {
            if (order != SortOrder.AbsoluteNumber && file.FolderSeason is > 0 and var folderSeason)
            {
                var inSeason = Within(new EpisodeSpan(folderSeason, absolute.First, folderSeason, absolute.Last));
                if (inSeason.Count > 0)
                    return inSeason;
            }

            return AtAbsolute(absolute.First, absolute.Last);
        }

        return file.Spans
            .SelectMany(span =>
            {
                // With absolute order, "S01E17" means the seventeenth episode of the show.
                if (order == SortOrder.AbsoluteNumber && span is { StartSeason: 1, EndSeason: 1 })
                    return AtAbsolute(span.StartEpisode, span.EndEpisode);
                return Within(span);
            })
            .Distinct()
            .ToList();

        List<Episode> Within(EpisodeSpan span) =>
            regular.Where(episode => span.Contains(episode.Season, episode.EpisodeNumber)).ToList();

        List<Episode> AtAbsolute(int first, int last) =>
            byAbsolute
                .Where(entry => entry.Key >= first && entry.Key <= last)
                .Select(entry => entry.Value)
                .ToList();
    }

    private static List<Episode> FindSpecials(LibraryEpisodeFile file, Episode[] specials)
    {
        // The title is the better evidence: services don't agree on the numbers of specials.
        var name = $" {TitleSimilarity.Normalize(System.IO.Path.GetFileNameWithoutExtension(file.Path))} ";
        var byTitle = specials
            .Where(episode =>
                TitleSimilarity.Normalize(episode.Title) is { Length: >= ShortestSpecialTitle } title &&
                name.Contains($" {title} ", StringComparison.Ordinal))
            .ToList();
        if (byTitle.Count > 0)
            return byTitle;

        return specials
            .Where(episode => file.Spans.Any(span => span.Contains(episode.Season, episode.EpisodeNumber)))
            .ToList();
    }
}
