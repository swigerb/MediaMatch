namespace MediaMatch.Core.Configuration;

/// <summary>
/// The naming styles offered in Settings, and how a saved pattern set maps to one of them.
/// </summary>
public static class NamingStyles
{
    /// <summary>Plex library folders.</summary>
    public const string Plex = "Plex";

    /// <summary>Jellyfin library folders, which use the same patterns as Plex.</summary>
    public const string Jellyfin = "Jellyfin";

    /// <summary>Kodi library folders, which use the same patterns as Plex.</summary>
    public const string Kodi = "Kodi";

    /// <summary>Renames files in their current folders.</summary>
    public const string SimpleInPlace = "Simple In-Place";

    /// <summary>Patterns that the user wrote or changed.</summary>
    public const string Custom = "Custom";

    /// <summary>The Simple In-Place movie pattern.</summary>
    public const string InPlaceMoviePattern = "{n} ({y}){extension}";

    /// <summary>The Simple In-Place TV series pattern.</summary>
    public const string InPlaceSeriesPattern = "{n} - {s00e00} - {t}{extension}";

    /// <summary>The Simple In-Place anime pattern.</summary>
    public const string InPlaceAnimePattern = InPlaceSeriesPattern;

    /// <summary>Gets every naming style in the order Settings shows them.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Plex, Jellyfin, Kodi, SimpleInPlace, Custom];

    /// <summary>Returns the style's canonical name, or null when it is not a naming style.</summary>
    public static string? Normalize(string? style) =>
        All.FirstOrDefault(name => string.Equals(name, style?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Returns the naming style that the patterns follow. A saved Plex, Jellyfin or Kodi choice
    /// counts only while the patterns are still the library defaults, and Simple In-Place only
    /// while they are still its patterns. Other patterns, or a saved Custom choice, are Custom.
    /// Settings saved before the choice was stored show the library defaults as Plex.
    /// </summary>
    public static string Resolve(string? savedStyle, string movie, string series, string anime)
    {
        var saved = Normalize(savedStyle);
        if (saved == Custom)
            return Custom;

        if (movie == InPlaceMoviePattern &&
            series == InPlaceSeriesPattern &&
            anime == InPlaceAnimePattern)
        {
            return SimpleInPlace;
        }

        if (movie == RenameSettings.DefaultMoviePattern &&
            series == RenameSettings.DefaultSeriesPattern &&
            anime == RenameSettings.DefaultAnimePattern)
        {
            return saved is Jellyfin or Kodi ? saved : Plex;
        }

        return Custom;
    }
}
