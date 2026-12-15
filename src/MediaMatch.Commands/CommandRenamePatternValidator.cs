using MediaMatch.Application.Expressions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands;

public static class CommandRenamePatternValidator
{
    private static readonly ScribanExpressionEngine ExpressionEngine = new();

    public static bool TryValidate(string pattern, out string? error)
    {
        if (ExpressionEngine.Validate(pattern, out var validationError))
        {
            error = null;
            return true;
        }

        error = $"Invalid pattern: {validationError}";
        return false;
    }

    public static IReadOnlyList<string> Validate(
        AppSettings? settings,
        string? pattern = null,
        string? movieFormat = null,
        string? episodeFormat = null)
    {
        var candidates = new List<(string Name, string? Pattern)>();
        if (settings is not null)
        {
            candidates.Add(("movie_pattern", settings.RenamePatterns.MoviePattern));
            candidates.Add(("series_pattern", settings.RenamePatterns.SeriesPattern));
            candidates.Add(("anime_pattern", settings.RenamePatterns.AnimePattern));
            candidates.Add(("music_pattern", settings.MusicRenamePattern));
        }

        candidates.Add(("--pattern", pattern));
        candidates.Add(("--movie-format", movieFormat));
        candidates.Add(("--episode-format", episodeFormat));

        var errors = new List<string>();
        foreach (var candidate in candidates)
        {
            if (candidate.Pattern is null)
                continue;
            if (!TryValidate(candidate.Pattern, out var error))
                errors.Add($"{candidate.Name}: {error}");
        }

        return errors.Distinct(StringComparer.Ordinal).ToArray();
    }
}
