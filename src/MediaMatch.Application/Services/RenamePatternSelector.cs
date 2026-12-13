using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;

namespace MediaMatch.Application.Services;

/// <summary>
/// Selects a per-media rename template while preserving explicit override values.
/// </summary>
public static class RenamePatternSelector
{
    /// <summary>
    /// Selects an explicit per-media override when present, otherwise the configured default.
    /// </summary>
    public static string Select(
        AppSettings settings,
        MediaType mediaType,
        RenamePatternOverrides? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var selectedOverride = mediaType switch
        {
            MediaType.Movie => overrides?.Movie,
            MediaType.TvSeries => overrides?.Series,
            MediaType.Anime => overrides?.Anime,
            MediaType.Music => overrides?.Music,
            _ => null
        };
        if (selectedOverride is not null)
            return selectedOverride;

        return mediaType switch
        {
            MediaType.Movie => settings.RenamePatterns.MoviePattern,
            MediaType.TvSeries => settings.RenamePatterns.SeriesPattern,
            MediaType.Anime => settings.RenamePatterns.AnimePattern,
            MediaType.Music => settings.MusicRenamePattern,
            _ => throw new ArgumentOutOfRangeException(nameof(mediaType), mediaType, "No rename pattern.")
        };
    }
}

/// <summary>
/// Per-media pattern overrides. A null value falls back; an empty string is explicit.
/// </summary>
public sealed record RenamePatternOverrides(
    string? Movie = null,
    string? Series = null,
    string? Anime = null,
    string? Music = null);
