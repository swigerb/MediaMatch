using MediaMatch.Core.Providers;

namespace MediaMatch.Application.Metadata;

/// <summary>Curated, kind-scoped values accepted by automatic matching selectors.</summary>
public static class DatasourceSelectionCatalog
{
    private static readonly IReadOnlyDictionary<string, string> LegacySelections =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["themoviedb"] = "tmdb",
            ["themoviedbtv"] = "tmdb_tv",
            ["themoviedb_tv"] = "tmdb_tv",
            ["tmdbtv"] = "tmdb_tv",
            ["omdbtv"] = "omdb_tv",
            ["thetvdb"] = "tvdb",
            ["imdblocal"] = "imdb-local",
            ["localimdb"] = "imdb-local"
        };

    public static IReadOnlyList<DatasourceSelection> Items { get; } =
    [
        new("tvmaze", "tvmaze", MediaKinds.TvEpisode, "TVmaze (Free)", "MatchWithTvMazeMenuItem"),
        new("tmdb", "tmdb_tv", MediaKinds.TvEpisode, "TMDB - TV (API Key)", "DatasourceTmdbTvMenuItem"),
        new("tvdb", "tvdb", MediaKinds.TvEpisode, "TheTVDB (PIN/Key)", "DatasourceTvDbMenuItem"),
        new("omdb", "omdb_tv", MediaKinds.TvEpisode, "OMDb - TV (API Key)", "DatasourceOmdbTvMenuItem"),
        new("imdb-local", "imdb-local", MediaKinds.Movie, "Local IMDb Index (Offline)",
            "DatasourceImdbLocalMenuItem"),
        new("wikidata", "wikidata", MediaKinds.Movie, "Wikidata (Free)", "MatchWithWikidataMenuItem"),
        new("tmdb", "tmdb", MediaKinds.Movie, "TMDB - Movies (API Key)", "DatasourceTmdbMovieMenuItem"),
        new("omdb", "omdb", MediaKinds.Movie, "OMDb - Movies (API Key)", "DatasourceOmdbMovieMenuItem"),
        new("anilist", "anilist", MediaKinds.Anime, "AniList (Free)", "DatasourceAniListMenuItem"),
        new("jikan", "jikan", MediaKinds.Anime, "Jikan (Free)", "DatasourceJikanMenuItem")
    ];

    public static DatasourceSelection? Find(string? selectionValue)
    {
        if (string.IsNullOrWhiteSpace(selectionValue))
            return null;

        var value = selectionValue.Trim();
        if (LegacySelections.TryGetValue(value, out var legacyValue))
            value = legacyValue;

        return Items.FirstOrDefault(item =>
            item.SelectionValue.Equals(value, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A persisted/user-visible selection and its canonical provider scope.</summary>
public sealed record DatasourceSelection(
    string ProviderId,
    string SelectionValue,
    MediaKinds RequiredKind,
    string FallbackLabel,
    string AutomationId);
