namespace MediaMatch.Application.Expressions;

/// <summary>
/// User-facing names for the metadata bindings exposed by <see cref="MediaBindings"/>.
/// Wording follows the Expression Editor token catalog (App <c>ExpressionEditorViewModel</c>),
/// resolved per media kind where a shorthand token means different fields.
/// </summary>
internal static class ExpressionTokenDisplayNames
{
    /// <summary>Phrase used when a binding has no known display name.</summary>
    public const string Fallback = "A metadata value";

    private static readonly Dictionary<string, string> SharedNames = new(StringComparer.Ordinal)
    {
        ["y"] = "Year",
        ["ext"] = "File extension",
        ["extension"] = "File extension",
        ["fn"] = "Original file name",
        ["file"] = "Original file path",
        ["s"] = "Season number",
        ["e"] = "Episode number",
        ["s00"] = "Season number",
        ["e00"] = "Episode number",
        ["s00e00"] = "Season and episode number",
        ["sxe"] = "Season and episode number",
        ["airdate"] = "Episode air date",
        ["absolute"] = "Absolute episode number",
        ["jellyfin"] = "Jellyfin-compatible name",
        ["plex"] = "Plex-compatible name",
        ["genre"] = "Genre",
        ["genres"] = "Genre",
        ["rating"] = "Rating",
        ["director"] = "Director name",
        ["actors"] = "Cast member name",
        ["imdb"] = "IMDb ID",
        ["tmdb"] = "TMDb ID",
        ["certification"] = "Content certification",
        ["artist"] = "Track artist",
        ["album"] = "Album name",
        ["albumartist"] = "Album artist",
        ["title"] = "Track title",
        ["featuring"] = "Featured artists",
        ["track"] = "Track number",
        ["disc"] = "Disc number",
        ["resolution"] = "Video resolution",
        ["hdr"] = "HDR format",
        ["dovi"] = "Dolby Vision flag",
        ["acf"] = "Audio channel format",
        ["bitdepth"] = "Video bit depth",
        ["tmdbid"] = "TMDb ID",
        ["imdbid"] = "IMDb ID",
        ["tvdbid"] = "TVDB ID",
        ["tvmazeid"] = "TVmaze ID",
        ["vf"] = "Video format",
        ["vc"] = "Video codec",
        ["ac"] = "Audio codec",
        ["channels"] = "Audio channels",
        ["edition"] = "Edition",
    };

    /// <summary>Gets every name <see cref="Resolve"/> can return, including <see cref="Fallback"/>.</summary>
    public static IReadOnlySet<string> All { get; } = SharedNames.Keys
        .Append("n")
        .Append("t")
        .SelectMany(token => Enum.GetValues<ExpressionMediaKind>().Select(kind => Resolve(token, kind)))
        .Append(Fallback)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Returns the display name for <paramref name="token"/>, or <see cref="Fallback"/>
    /// when the binding is unknown (for example a custom or misspelled token).
    /// </summary>
    public static string Resolve(string token, ExpressionMediaKind kind) =>
        token switch
        {
            "n" => kind switch
            {
                ExpressionMediaKind.Episode => "Series name",
                ExpressionMediaKind.Music => "Track artist",
                _ => "Movie title",
            },
            "t" => kind switch
            {
                ExpressionMediaKind.Episode => "Episode title",
                ExpressionMediaKind.Music => "Track title",
                _ => "Movie title",
            },
            _ => SharedNames.TryGetValue(token, out var name) ? name : Fallback,
        };
}

/// <summary>Media shape of a binding set, used to disambiguate shorthand tokens.</summary>
internal enum ExpressionMediaKind
{
    Movie,
    Episode,
    Music,
}
