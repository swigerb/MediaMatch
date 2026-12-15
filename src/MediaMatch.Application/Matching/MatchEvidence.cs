using MediaMatch.Application.Detection;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Matching;

/// <summary>Computes conservative identity evidence from release metadata and provider records.</summary>
public static class MatchEvidence
{
    /// <summary>Returns the strongest normalized title similarity across the candidate names.</summary>
    public static float TitleSimilarity(string expected, params string?[] candidates) =>
        global::MediaMatch.Core.Matching.TitleSimilarity.Compare(expected, candidates);

    /// <summary>Computes movie confidence only when normalized title and supplied year agree.</summary>
    public static float MovieConfidence(ReleaseInfo releaseInfo, Movie movie)
    {
        if (TitleSimilarity(releaseInfo.CleanTitle, movie.Name) < 1f)
            return 0f;

        if (releaseInfo.Year.HasValue && releaseInfo.Year.Value != movie.Year)
            return 0f;

        return releaseInfo.Year.HasValue ? 0.97f : 0.86f;
    }

    /// <summary>Checks that a provider's series identity agrees with the parsed filename title.</summary>
    public static bool SeriesTitleMatches(ReleaseInfo releaseInfo, SearchResult series)
        => SeriesTitleMatches(releaseInfo.CleanTitle, series);

    /// <summary>Checks that a provider's series identity agrees with an exact parsed title.</summary>
    public static bool SeriesTitleMatches(string expectedTitle, SearchResult series)
    {
        var aliases = series.AliasNames ?? [];
        return TitleSimilarity(
            expectedTitle,
            [series.Name, .. aliases]) >= 1f;
    }
}
