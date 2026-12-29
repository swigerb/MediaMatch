namespace MediaMatch.Infrastructure.Http;

/// <summary>Stable named-client identifiers used by provider composition.</summary>
public static class ProviderHttpClientNames
{
    public const string TvMaze = "tvmaze";
    public const string Wikidata = "wikidata";
    public const string AniList = "anilist";
    public const string Jikan = "jikan";
    public const string Tmdb = "tmdb";
    public const string Omdb = "omdb";
    public const string Tvdb = "tvdb";
    public const string OpenSubtitles = "opensubtitles";
    public const string AniDb = "anidb";
    public const string ImdbDatasets = "imdb-datasets";
    public const string AcoustId = "acoustid";
    public const string MusicBrainz = "musicbrainz";

    /// <summary>Gets the name that people know a provider by.</summary>
    public static string GetDisplayName(string providerId) => providerId switch
    {
        TvMaze => "TVmaze",
        Wikidata => "Wikidata",
        AniList => "AniList",
        Jikan => "Jikan",
        Tmdb => "TMDB",
        Omdb => "OMDb",
        Tvdb => "TheTVDB",
        OpenSubtitles => "OpenSubtitles",
        AniDb => "AniDB",
        AcoustId => "AcoustID",
        MusicBrainz => "MusicBrainz",
        _ => providerId
    };
}
