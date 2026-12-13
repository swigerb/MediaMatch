using MediaMatch.Application.Detection;
using MediaMatch.Core.Matching;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Matching.Metrics;

/// <summary>
/// Computes similarity between two season/episode identifiers, returning 1.0 for exact match and 0.5 for partial match.
/// </summary>
public sealed class SeasonEpisodeMetric : ISimilarityMetric
{
    private static readonly ReleaseInfoParser Parser = new();

    /// <inheritdoc/>
    public string Name => "SeasonEpisode";

    /// <inheritdoc/>
    public float GetSimilarity(object? a, object? b)
    {
        if (!TryExtract(a, out var sa, out var ea) || !TryExtract(b, out var sb, out var eb))
            return 0.0f;

        var seasonMatch = sa == sb;
        var episodeMatch = ea == eb;

        if (seasonMatch && episodeMatch)
            return 1.0f;
        if (seasonMatch || episodeMatch)
            return 0.5f;

        return 0.0f;
    }

    private static bool TryExtract(object? value, out int season, out int episode)
    {
        season = 0;
        episode = 0;

        if (value is null)
            return false;

        if (value is Episode ep)
        {
            season = ep.Season;
            episode = ep.EpisodeNumber;
            return true;
        }

        // Parse only the filename identity. Directory names can contain a season-pack
        // marker that differs from the actual file.
        var text = value.ToString();
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var fileName = Path.GetFileName(text);
        var parsed = Parser.ParseSeasonEpisode(fileName);
        if (parsed is not null)
        {
            season = parsed.Season;
            episode = parsed.Episode;
            return true;
        }

        return false;
    }
}
